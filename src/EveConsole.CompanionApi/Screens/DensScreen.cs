using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;

namespace EveConsole.Companion;

/// <summary>The characters' mercenary dens, and the operations each offers.</summary>
public sealed class DensScreen(MercenaryDenStore store) : ICompanionScreen
{
    public string Id   => "dens";
    public string Name => ShellText.NavMercenaryDens;
    public string Icon => "boxes";
    public string Heading => ShellText.NavGroupCorp;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var (dens, level) = await store.LoadAsync(ct).ConfigureAwait(false);
        var now = AppClock.UtcNow;
        return Say.Listed(new(now, [], Find: "here", Empty: CorpText.DenNone), dens, d => Row(d, level, now));
    }

    private static bool Open(MercenaryOperationInfo o) => o.State is "Available" or "Started";

    private static ScreenRow Row(MercenaryDenInfo d, int anarchyLevel, DateTimeOffset now)
    {
        var place  = d.Security is { } security ? $"{d.SystemName} {SecurityLevel.Text(security)}" : d.SystemName;
        var read   = d.ReadAt is not null;
        var open   = d.Operations.Count(Open);
        var timer  = d.ReinforcedUntil is { } until && until > now ? d.ReinforcedUntil : null;
        var unruly = read && d.AnarchyLevel >= anarchyLevel;
        var state  = CorpStructureWords.DenStateLabel(d.State);
        return new(d.Planet.Length > 0 ? d.Planet : place, Say.Lines(Say.Dots(d.Owner, state), read ? Say.Dots($"{CorpText.DenColAnarchy} {CorpStructureWords.Level(d.AnarchyLevel)}", $"{CorpText.DenColDevelopment} {CorpStructureWords.Level(d.DevelopmentLevel)}") : null),
            read ? $"{d.Infomorphs:N0}" : null, open > 0 ? $"{CorpText.DenColOperations}: {open:N0}" : null, Tone: timer is not null || d.State == "Disabled" ? "bad" : unruly ? "warn" : null, Picture: d.TypeId > 0 ? Say.Type(d.TypeId) : null, Until: timer,
            More: Say.Filled(
                Say.Facts(CorpText.DenSectionDen,
                    (CorpText.DenColOwner, d.Owner), (CorpText.DenColPlanet, d.Planet), (CorpText.CsColSystem, place), (CorpText.CsColRegion, d.RegionName), (CorpText.CsColState, state), (CorpText.DenColSkyhookOwner, d.SkyhookCorporation),
                    (CorpText.DenColInfomorphs, read ? $"{d.Infomorphs:N0}" : null), (CorpText.DenColPerHour, d.InfomorphsPerHour is { } h ? h.ToString(h < 10 ? "N1" : "N0") : null),
                    (CorpText.DenColDevelopment, read ? CorpStructureWords.DenLevel(d.DevelopmentLevel, d.DevelopmentAmount) : null), (CorpText.DenColAnarchy, read ? CorpStructureWords.DenLevel(d.AnarchyLevel, d.AnarchyAmount) : null),
                    (CorpText.CsReinforcedUntil, timer is { } t ? $"{PiFormat.When(t)} ({PiFormat.Relative(t, now)})" : null)),
                new(CorpText.DenSectionOperations, [.. d.Operations.OrderBy(o => o.Expires).Select(o => new ScreenRow(CorpStructureWords.OperationState(o.State), Under: Say.When(o.Expires), Tone: Open(o) ? "good" : "dim", Until: Open(o) && o.Expires > now ? o.Expires : null))])));
    }
}
