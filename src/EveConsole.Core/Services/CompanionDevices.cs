using System.Security.Cryptography;
using System.Text;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>The phones let in, and the codes on a PC's screen that let another in.</summary>
public sealed class CompanionDevices(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>How long a code is good for.</summary>
    public static readonly TimeSpan OfferLife = TimeSpan.FromMinutes(10);
    /// <summary>How often a phone's being here is written down.</summary>
    private static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(1);

    public async Task<List<CompanionDevice>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return [.. (await db.CompanionDevices.AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).OrderBy(d => d.CreatedAt)];
    }

    public async Task<CompanionDevice?> FindAsync(string id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.CompanionDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
    }

    /// <summary>Off the list, and turned away from its next question on.</summary>
    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.CompanionDevices.Where(d => d.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    public async Task RemoveAllAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.CompanionDevices.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.CompanionOffers.ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    public async Task SeenAsync(CompanionDevice device, CancellationToken ct = default)
    {
        var now = AppClock.UtcNow;
        if (device.LastSeenAt is { } last && now - last < SeenEvery) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.CompanionDevices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, now), ct).ConfigureAwait(false);
    }

    // ── Letting one in ───────────────────────────────────────────────────────

    /// <summary>Another code: its secret, in base 64 for links. Those that were used or ran out are cleared away.</summary>
    public async Task<string> OfferAsync(CancellationToken ct = default)
    {
        var secret = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        var now = AppClock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.CompanionOffers.RemoveRange((await db.CompanionOffers.ToListAsync(ct).ConfigureAwait(false)).Where(o => o.ExpiresAt < now));
        db.CompanionOffers.Add(new CompanionOffer { Hash = Hash(secret), ExpiresAt = now + OfferLife });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return secret;
    }

    public async Task<CompanionDevice?> FindByKeyAsync(string publicKey, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.CompanionDevices.AsNoTracking().FirstOrDefaultAsync(d => d.PublicKey == publicKey, ct).ConfigureAwait(false);
    }

    /// <summary>The newest code on a PC's screen that waits for a phone, by its hash, or null when none does.</summary>
    public async Task<string?> OfferedAsync(CancellationToken ct = default)
    {
        var now = AppClock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return (await db.CompanionOffers.AsNoTracking().Where(o => o.DeviceId == null).ToListAsync(ct).ConfigureAwait(false)).Where(o => o.ExpiresAt > now).MaxBy(o => o.ExpiresAt)?.Hash;
    }

    /// <summary>The phone a code let in, or null while it has let none.</summary>
    public async Task<CompanionDevice?> LetInByAsync(string secret, CancellationToken ct = default)
    {
        var hash = Hash(secret);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var id = await db.CompanionOffers.AsNoTracking().Where(o => o.Hash == hash).Select(o => o.DeviceId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return id is null ? null : await db.CompanionDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
    }

    /// <summary>The code is not shown any more, so it lets nobody in.</summary>
    public async Task WithdrawAsync(string secret, CancellationToken ct = default)
    {
        var hash = Hash(secret);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.CompanionOffers.Where(o => o.Hash == hash).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Lets a phone in by a code, or returns null when the code is not one, ran out or was used.</summary>
    public async Task<CompanionDevice?> LetInAsync(string secret, string name, string platform, byte[] publicKey, CancellationToken ct = default)
    {
        var hash = Hash(secret);
        var now = AppClock.UtcNow;
        var device = new CompanionDevice
        {
            Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), Name = name, Platform = platform,
            PublicKey = Convert.ToBase64String(publicKey), CreatedAt = now, LastSeenAt = now,
        };
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var offer = await db.CompanionOffers.AsNoTracking().FirstOrDefaultAsync(o => o.Hash == hash, ct).ConfigureAwait(false);
        if (offer is null || offer.DeviceId is not null || offer.ExpiresAt < now) return null;
        // One step: a code taken for a phone that is then not on the list would be spent for nothing.
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        // ⚠️ Taken by the write itself, so that of two phones with one code at one moment only one is let in.
        if (await db.CompanionOffers.Where(o => o.Hash == hash && o.DeviceId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.DeviceId, device.Id), ct).ConfigureAwait(false) != 1) return null;
        // ⚠️ A phone has one key, and one place on the list: taken off it, it must not have another left.
        db.CompanionDevices.RemoveRange(await db.CompanionDevices.Where(d => d.PublicKey == device.PublicKey).ToListAsync(ct).ConfigureAwait(false));
        db.CompanionDevices.Add(device);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return device;
    }

    private static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
