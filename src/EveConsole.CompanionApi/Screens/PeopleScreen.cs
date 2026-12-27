using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Intel;

namespace EveConsole.Companion;

/// <summary>Who somebody is: any pilot, corporation or alliance by name, with where a pilot was last seen, their record and the kills known here.</summary>
public sealed class PeopleScreen(EntityBrowserService people, KillmailBrowserService kills) : ICompanionScreen
{
    private const int Most = 50, MostKills = 30, MostHistory = 40, Shortest = 2;
    private const string Pilots = "pilots", Corps = "corps", Alliances = "alliances";

    /// <summary>How long the game and zKillboard may take. Whatever is not there by then is left out, for the rest to be there.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);

    public string Id   => "people";
    public string Name => ShellText.NavPlayerEntities;
    public string Icon => "search";

    /// <summary>The page about a pilot, for a row of another screen to open. None for somebody who is not one.</summary>
    internal static string? Pilot(long id) => id > 0 ? Page(EntityKind.Pilot, id) : null;

    private static string? Page(EntityKind? kind, long id) => kind switch
    {
        EntityKind.Pilot      => string.Create(CultureInfo.InvariantCulture, $"people/p{id}"),
        EntityKind.PlayerCorp => string.Create(CultureInfo.InvariantCulture, $"people/c{id}"),
        EntityKind.Alliance   => string.Create(CultureInfo.InvariantCulture, $"people/a{id}"),
        _                     => null,
    };

    private static string? Picture(EntityKind? kind, long id) => kind switch
    {
        EntityKind.Pilot                             => Say.Portrait(id),
        EntityKind.PlayerCorp or EntityKind.NpcCorp  => Say.Corporation(id),
        EntityKind.Alliance                          => Say.Alliance(id),
        _                                            => null,
    };

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ct).ConfigureAwait(false);

        var (show, kind) = ask.Show switch { Corps => (Corps, EntityKind.PlayerCorp), Alliances => (Alliances, EntityKind.Alliance), _ => (Pilots, EntityKind.Pilot) };
        var text  = ask.Find?.Trim() ?? "";
        var found = text.Length < Shortest ? [] : await people.SearchShownAsync(kind, text, ct).ConfigureAwait(false);
        return Say.Listed(new(AppClock.UtcNow, [], Show: show, Find: "pc", Empty: text.Length < Shortest ? PhoneText.PeopleHello : PhoneText.PeopleNone,
            Note: found.Count > Most ? string.Format(PhoneText.OnlyFirst, Most, found.Count) : null,
            Choices: [new(Pilots, CorpText.TabPilots), new(Corps, CorpText.TabCorporations), new(Alliances, CorpText.TabAlliances)]),
            found.Take(Most).ToList(), m => new(m.Name, Picture: Picture(kind, m.Id), Opens: Page(kind, m.Id)));
    }

    private async Task<ScreenReply> OneAsync(string page, CancellationToken ct)
    {
        EntityKind? kind = page is [var letter, ..] ? letter switch { 'p' => EntityKind.Pilot, 'c' => EntityKind.PlayerCorp, 'a' => EntityKind.Alliance, _ => null } : null;
        if (kind is not { } what || !long.TryParse(page.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) throw new GoneException();

        var asked   = InTimeAsync(t => people.EnrichAsync(what, id, t), ct);
        var record  = InTimeAsync(t => kills.ZkbStatsAsync(what, id, t), ct);
        var history = InTimeAsync(t => what switch
        {
            EntityKind.Pilot      => people.CharacterCorpHistoryAsync(id, t),
            EntityKind.PlayerCorp => people.CorpAllianceHistoryAsync(id, t),
            _                     => Task.FromResult<List<EntityHistoryRow>>([]),
        }, ct);
        var known = kills.GetListAsync(0, MostKills, entityKind: what, entityId: id, ct: ct);
        var seen  = what == EntityKind.Pilot ? await people.LastSeenAsync(id, ct).ConfigureAwait(false) : null;
        await Task.WhenAll(asked, record, history, known).ConfigureAwait(false);

        // After the asking: a name this PC did not have is kept by it.
        var detail = await people.DetailAsync(what, id, ct).ConfigureAwait(false) ?? throw new GoneException();
        var (facts, description, name) = await asked.ConfigureAwait(false);
        var stats = (await record.ConfigureAwait(false))?.Stats;
        facts ??= [];

        return new(AppClock.UtcNow, Say.Filled(
        [
            stats is null ? null : Record(stats),
            seen is { } s ? new("", [new(IntelWords.LastSeen(s.Row, s.System, AppClock.UtcNow), Opens: MapScreen.Page(s.Row.SystemId))]) : null,
            new("", [.. facts.Where(f => Picture(f.LinkKind, f.LinkId) is not null && f.LinkId > 0).Select(f => new ScreenRow(f.Value, f.Label, Picture: Picture(f.LinkKind, f.LinkId), Opens: Page(f.LinkKind, f.LinkId)))]),
            Say.Facts("", [.. facts.Where(f => Picture(f.LinkKind, f.LinkId) is null).Select(f => (f.Label, (string?)f.Value))]),
            Say.Text(CorpText.TabDescription, description),
            new(PhoneText.PeopleKills, [.. (await known.ConfigureAwait(false)).Rows.Select(k => KillmailsScreen.Row(k, IsVictim(k, what, id), true))]),
            new(what == EntityKind.Pilot ? CorpText.TabCorpHistory : CorpText.TabAllianceHistory, [.. (await history.ConfigureAwait(false) ?? []).Take(MostHistory).Select(h => History(h, what))]),
        ]), Title: name is { Length: > 0 } ? name : detail.Name, Note: facts.Count == 0 ? PhoneText.PeopleOnlyHere : null);
    }

    private static bool IsVictim(KillmailListRow k, EntityKind kind, long id) => id == (kind switch { EntityKind.Pilot => k.VictimCharId, EntityKind.PlayerCorp => k.VictimCorpId, _ => k.VictimAllianceId });

    private static ScreenRow History(EntityHistoryRow h, EntityKind of)
    {
        var kind = of == EntityKind.Pilot ? EntityKind.PlayerCorp : EntityKind.Alliance;
        return new(h.Alliance, $"{h.From} – {h.Until}", h.Duration, Tone: h.Closed ? "dim" : null, Picture: h.LinkId > 0 ? Picture(kind, h.LinkId) : null, Opens: h.LinkId > 0 ? Page(kind, h.LinkId) : null);
    }

    /// <summary>What zKillboard counts: all time, and beside it the last ninety days.</summary>
    private static ScreenSection Record(ZkillboardApiClient.ZkbStats stats)
    {
        var (all, lately) = (stats.AllTime, stats.Recent);
        return new("zKillboard",
        [
            new(CorpText.ZkbDestroyed, $"{IskText.Short(all.IskDestroyed)} ISK", $"{all.ShipsDestroyed:N0}"),
            new(CorpText.ZkbLost, $"{IskText.Short(all.IskLost)} ISK", $"{all.ShipsLost:N0}"),
            new(CorpText.ZkbDays90, Value: $"{lately.ShipsDestroyed:N0} / {lately.ShipsLost:N0}"),
            new(PhoneText.PeopleDanger, Value: all.Danger is { } danger ? $"{danger}%" : "—"),
        ], "figures");
    }

    /// <summary>What was asked for, or nothing where it takes too long.</summary>
    private static async Task<T?> InTimeAsync<T>(Func<CancellationToken, Task<T>> ask, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(Patience);
        try { return await ask(time.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return default; }
    }
}
