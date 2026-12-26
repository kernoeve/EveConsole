using System.Text.RegularExpressions;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>The probe scanner's words, in every language the game client has: what it calls an anomaly and a wormhole.</summary>
public sealed record ScannerWords(IReadOnlySet<string> Anomaly, IReadOnlySet<string> Wormhole);

/// <param name="Group">"" when not scanned that far, as is <paramref name="Name"/>.</param>
public sealed record ScannedSignature(string Code, string Group, string Name, bool IsWormhole);

/// <param name="Anomalies">How many cosmic anomalies the text had. They need no scanning, so they aren't kept.</param>
public sealed record ScannerPaste(IReadOnlyList<ScannedSignature> Signatures, int Anomalies);

/// <summary>What a paste did to the system's list.</summary>
public sealed record SignatureChanges(int New, int Still, int Gone, int Anomalies)
{
    public bool Any => New + Still > 0;
}

public enum SignatureState { New, Listed, Gone, BeforeDowntime }

/// <summary>Reads the list copied from the probe scanner window, and compares it with what is kept.</summary>
public static partial class SignatureList
{
    [GeneratedRegex("^[A-Z]{3}-[0-9]{3}$")] private static partial Regex Code { get; }

    /// <summary>One line for each site, its columns separated by tabs: id, signature or anomaly, kind of site, name, strength,
    /// distance. The last four are empty until scanned that far. Other lines are left out.</summary>
    public static ScannerPaste Read(string text, ScannerWords words)
    {
        var found     = new Dictionary<string, ScannedSignature>(StringComparer.Ordinal);
        var anomalies = 0;
        foreach (var line in text.Split('\n'))
        {
            // A name the client has no translation for ends in a star.
            var cells = line.Split('\t').Select(c => c.Trim().TrimEnd('*').Trim()).ToList();
            var at    = cells.FindIndex(Code.IsMatch);
            if (at < 0) continue;
            string Cell(int n) => at + n < cells.Count ? cells[at + n] : "";
            if (words.Anomaly.Contains(Cell(1))) { anomalies++; continue; }
            var read = new ScannedSignature(cells[at], Cell(2), Cell(3), words.Wormhole.Contains(Cell(2)));
            found[read.Code] = found.TryGetValue(read.Code, out var first) && first.Group.Length + first.Name.Length > read.Group.Length + read.Name.Length ? first : read;
        }
        return new ScannerPaste([.. found.Values], anomalies);
    }

    /// <summary>
    /// Brings <paramref name="kept"/> up to a paste, adding what is new to it. One the paste doesn't have is marked gone and stays:
    /// only part of the list may have been copied. What a scan had found stays when a later paste has less of it.
    /// </summary>
    public static SignatureChanges Merge(List<SystemSignature> kept, ScannerPaste paste, int systemId, DateTimeOffset now)
    {
        // Nothing read is not an empty system: something else was on the clipboard.
        if (paste.Signatures.Count == 0) return new SignatureChanges(0, 0, 0, paste.Anomalies);

        var downtime = LiveIntelService.LastDowntime(now);
        var byCode   = kept.ToDictionary(s => s.Code, StringComparer.Ordinal);
        int added = 0, still = 0, gone = 0;
        foreach (var read in paste.Signatures)
        {
            // One id from before downtime come up again is another signature.
            if (byCode.Remove(read.Code, out var row) && row.LastSeen >= downtime) still++;
            else
            {
                if (row is null) kept.Add(row = new SystemSignature { SystemId = systemId, Code = read.Code });
                row.Group = row.Name = row.WormholeType = row.LeadsTo = "";
                row.IsWormhole = false;
                row.FirstSeen  = now;
                added++;
            }
            if (read.Group.Length > 0) row.Group = read.Group;
            if (read.Name.Length  > 0) row.Name  = read.Name;
            row.IsWormhole |= read.IsWormhole;
            row.LastSeen    = now;
            row.GoneAt      = null;
        }
        // Those from before downtime have other ids now, so nothing is known of them.
        foreach (var missing in byCode.Values.Where(s => s.GoneAt is null && s.LastSeen >= downtime))
        {
            missing.GoneAt = now;
            gone++;
        }
        return new SignatureChanges(added, still, gone, paste.Anomalies);
    }

    /// <summary>Every signature has another id after the daily downtime, so one last seen before it can't be told apart any more.</summary>
    /// <param name="lastPaste">When the system's newest paste was.</param>
    public static SignatureState StateOf(SystemSignature s, DateTimeOffset lastPaste, DateTimeOffset now) =>
        s.GoneAt is not null                                ? SignatureState.Gone
        : s.LastSeen < LiveIntelService.LastDowntime(now)   ? SignatureState.BeforeDowntime
        : s.FirstSeen >= lastPaste                          ? SignatureState.New
        : SignatureState.Listed;
}

/// <summary>The signatures scanned in each system. In the database, so PCs that share one share what was scanned.</summary>
public sealed class SignatureStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>A signature lasts a few days at most, so one gone or unseen for longer is dropped at the next paste.</summary>
    private static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    private const int AnomalyGroup = 885, WormholeGroup = 988;

    private ScannerWords? _words;

    public async Task<List<SystemSignature>> ListAsync(int systemId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SystemSignatures.AsNoTracking().Where(s => s.SystemId == systemId).OrderBy(s => s.Code).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<SignatureChanges> PasteAsync(int systemId, string text, CancellationToken ct = default)
    {
        var paste = SignatureList.Read(text, await WordsAsync(ct).ConfigureAwait(false));
        try { return await StoreAsync(systemId, paste, ct).ConfigureAwait(false); }
        // Another PC pasted the same system at this moment and stored a signature first: once more, on top of its list.
        catch (DbUpdateException) { return await StoreAsync(systemId, paste, ct).ConfigureAwait(false); }
    }

    private async Task<SignatureChanges> StoreAsync(int systemId, ScannerPaste paste, CancellationToken ct)
    {
        var now = AppClock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var kept    = await db.SystemSignatures.Where(s => s.SystemId == systemId).ToListAsync(ct).ConfigureAwait(false);
        var before  = kept.ToHashSet();
        var changes = SignatureList.Merge(kept, paste, systemId, now);
        if (!changes.Any) return changes;
        db.SystemSignatures.AddRange(kept.Where(s => !before.Contains(s)));
        db.SystemSignatures.RemoveRange(before.Where(s => s.LastSeen < now - Keep));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return changes;
    }

    /// <summary>Keeps what was typed for a wormhole.</summary>
    public async Task SetWormholeAsync(long id, string type, string leadsTo, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SystemSignatures.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WormholeType, type).SetProperty(x => x.LeadsTo, leadsTo), ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SystemSignatures.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    /// <summary>From the static data, which names both groups in every language the client has. English is known without it.</summary>
    private async Task<ScannerWords> WordsAsync(CancellationToken ct)
    {
        if (_words is { } known) return known;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var names = await db.SdeNames.AsNoTracking().Where(n => n.Kind == SdeNameKind.Group && (n.Id == AnomalyGroup || n.Id == WormholeGroup))
                            .Select(n => new { n.Id, n.Name }).ToListAsync(ct).ConfigureAwait(false);
        HashSet<string> Of(int group, string english) => new([english, .. names.Where(n => n.Id == group).Select(n => n.Name)], StringComparer.OrdinalIgnoreCase);
        var words = new ScannerWords(Of(AnomalyGroup, "Cosmic Anomaly"), Of(WormholeGroup, "Wormhole"));
        // Read again next time while the static data isn't in yet.
        if (names.Count > 0) _words = words;
        return words;
    }
}
