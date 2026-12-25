using System.Collections.Concurrent;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Contacts: a character's, its alliance's and its corporation's.
/// </summary>
public sealed class ContactsFeed(EsiClient esi, AppErrorLogger errorLogger)
{
    public async Task<PollingResult> FetchContactsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAllPagesAsync<EsiContactData>(charId,
            $"characters/{charId}/contacts/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiContacts
            .Where(c => c.OwnerId == charId && c.OwnerType == "character")
            .ExecuteDeleteAsync(ct);

        db.EsiContacts.AddRange(r.Data!.Select(c => new ContactEntry
        {
            OwnerId     = charId,
            OwnerType   = "character",
            ContactId   = c.ContactId,
            ContactType = c.ContactType,
            Standing    = c.Standing,
            IsWatched   = c.IsWatched ?? false,
            IsBlocked   = c.IsBlocked ?? false,
        }));
        await db.SaveChangesAsync(ct);

        await FetchAllianceContactsAsync(charId, db, ct);
        return PollingResult.From(r);
    }

    // When each alliance's contacts were last read, and one gate per alliance: every member
    // character's contacts poll offers to read them, and only the first in a while needs to.
    private static readonly ConcurrentDictionary<long, DateTimeOffset> _allianceContactsRead = new();
    private static readonly ConcurrentDictionary<long, SemaphoreSlim>  _allianceContactsGate = new();
    private static readonly TimeSpan AllianceContactsEvery = TimeSpan.FromMinutes(5);

    // Who was refused which alliance's contacts, and when: not asked again through them for a day.
    private static readonly ConcurrentDictionary<(long Character, long Alliance), DateTimeOffset> _allianceRefused = new();
    private static readonly TimeSpan RefusalStands = TimeSpan.FromDays(1);

    private static readonly TimeSpan MembershipEvery = TimeSpan.FromHours(1);
    private static readonly SemaphoreSlim _membershipTurn = new(1, 1);
    private static DateTimeOffset _membershipAsOf = DateTimeOffset.MinValue;

    /// <summary>Whose contacts to ask for is decided by the alliance a character is in now.</summary>
    private async Task KeepMembershipAsync(AppDbContext db, CancellationToken ct)
    {
        await _membershipTurn.WaitAsync(ct);
        try
        {
            if (AppClock.UtcNow - _membershipAsOf >= MembershipEvery && await Membership.UpdateAsync(db, esi, ct))
                _membershipAsOf = AppClock.UtcNow;
        }
        finally { _membershipTurn.Release(); }
    }

    /// <summary>
    /// The alliance's contacts, read through one of its member characters, stored with
    /// <c>OwnerType = "alliance"</c> beside the characters' and corporations' own.
    ///
    /// <para>⚠️ Where coalition standings live. Blues are usually set once, on the alliance, not
    /// on every pilot or corporation — and only character and corporation contacts were read, so
    /// an ally blue only by the alliance's standing showed on the live map as hostile, and the
    /// intel alarm would have called them in as they killed a target. Everything that asks "is
    /// this one blue" reads EsiContacts by standing, whoever set it, so these count at once.</para>
    ///
    /// <para>Best effort, and never the character poll's failure: a refused read leaves the
    /// alliance's stored contacts as they were, says so once, and is left to the other members.
    /// A character without the alliance scope is not asked through at all.</para>
    ///
    /// <para>⚠️ Replaced in one transaction. Deleting and then inserting left a moment with no
    /// alliance blues at all, and a map or alarm reading then would see every ally as hostile.</para>
    /// </summary>
    private async Task FetchAllianceContactsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        await KeepMembershipAsync(db, ct);
        var member = await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == charId, ct);
        if (member?.AllianceId is not > 0 || !member.HasScope("esi-alliances.read_contacts.v1")) return;
        long alliance = member.AllianceId.Value;
        if (_allianceRefused.TryGetValue((charId, alliance), out var refused) && AppClock.UtcNow - refused < RefusalStands) return;

        var gate = _allianceContactsGate.GetOrAdd(alliance, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);   // another member may be reading them now, or be refused them
        try
        {
            if (_allianceContactsRead.TryGetValue(alliance, out var last)
                && AppClock.UtcNow - last < AllianceContactsEvery)
                return;

            var r = await esi.ExecuteAllPagesAsync<EsiContactData>(charId,
                $"alliances/{alliance}/contacts/", ct);
            if (r.StatusCode == 403)
            {
                var said = _allianceRefused.Any(p => p.Key.Alliance == alliance && AppClock.UtcNow - p.Value < RefusalStands);
                _allianceRefused[(charId, alliance)] = AppClock.UtcNow;
                if (!said)
                    errorLogger.Warn(nameof(EsiPollingService), $"alliance contacts for {alliance}",
                        $"ESI refused them to {member.Name}, who is not asked through again for a day. Without them, who is blue by the alliance's standings is not known.", r.Error);
                return;
            }
            if (!r.IsSuccess || r.Data is null)
            {
                if (r.StatusCode is not (420 or 429))
                    errorLogger.LogCall(esi, nameof(EsiPollingService), $"alliance contacts for {alliance}", r.StatusCode, r.NotSent, $"HTTP {r.StatusCode}", r.Error);
                return;
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.EsiContacts
                .Where(c => c.OwnerId == alliance && c.OwnerType == "alliance")
                .ExecuteDeleteAsync(ct);
            db.EsiContacts.AddRange(r.Data.Select(c => new ContactEntry
            {
                OwnerId     = alliance,
                OwnerType   = "alliance",
                ContactId   = c.ContactId,
                ContactType = c.ContactType,
                Standing    = c.Standing,
            }));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _allianceContactsRead[alliance] = AppClock.UtcNow;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(EsiPollingService), $"alliance contacts for {alliance}", ex.Message); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
        }
        finally { gate.Release(); }
    }

    public async Task<PollingResult> FetchCorpContactsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiContactData>(
            corpId, $"corporations/{corpId}/contacts/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiContacts
            .Where(c => c.OwnerId == corpId && c.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiContacts.AddRange(r.Data!.Select(c => new ContactEntry
        {
            OwnerId     = corpId,
            OwnerType   = "corporation",
            ContactId   = c.ContactId,
            ContactType = c.ContactType,
            Standing    = c.Standing,
            IsWatched   = c.IsWatched ?? false,
            IsBlocked   = c.IsBlocked ?? false,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
