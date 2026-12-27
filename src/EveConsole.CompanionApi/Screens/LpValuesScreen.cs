using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What a loyalty point is worth at each corporation: those the characters have points with first.</summary>
public sealed class LpValuesScreen(LpValueService values) : ICompanionScreen
{
    private const int ChartDays = 365;

    public string Id   => "lp";
    public string Name => ShellText.NavLpMarketValues;
    public string Icon => "medal";
    public string Heading => ShellText.NavGroupMarket;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var all = await values.CurrentAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(all, page, ct).ConfigureAwait(false);

        var best = all.Values.OrderByDescending(v => v.IskPerLp).ToList();
        ScreenRow Row(LpCorpValue v)
        {
            var held = Held(all, v);
            return new(Called(all, v), Best(all, v), LpValueService.Shown(v.IskPerLp), held > 0 ? string.Format(PhoneText.LpHeld, held) : null,
                Picture: Say.Corporation(v.CorporationId), Opens: string.Create(CultureInfo.InvariantCulture, $"lp/{v.CorporationId}"));
        }
        return new(AppClock.UtcNow, Say.Filled(
        [
            new(PhoneText.LpYours, [.. best.Where(v => Held(all, v) > 0).OrderByDescending(v => Held(all, v) * v.IskPerLp).Select(Row)]),
            new(PhoneText.LpOthers, [.. best.Where(v => Held(all, v) == 0).Select(Row)]),
        ]), Find: "here", Note: PhoneText.LpAbout, Empty: MarketText.StatusNoLpValues);
    }

    private static int Held(LpValues all, LpCorpValue v) => all.MostHeld.GetValueOrDefault(v.CorporationId);
    private static string Called(LpValues all, LpCorpValue v) => SdeNames.NpcCorporation(v.CorporationId, all.Corporations.GetValueOrDefault(v.CorporationId, ""));
    private static string? Best(LpValues all, LpCorpValue v) =>
        v.BestTypeId > 0 ? string.Format(PhoneText.LpBest, SdeNames.Type(v.BestTypeId, all.TypeNames.GetValueOrDefault(v.BestTypeId, "")), LpValueService.Shown(v.BestIskPerLp)) : null;

    private async Task<ScreenReply> OneAsync(LpValues all, string page, CancellationToken ct)
    {
        if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || all.Values.Find(v => v.CorporationId == id) is not { } v) throw new GoneException();
        var held = Held(all, v);
        var days = await values.HistoryAsync(id, AppClock.UtcNow.UtcDateTime.Date.AddDays(-ChartDays), ct).ConfigureAwait(false);
        return new(AppClock.UtcNow, Say.Filled(
        [
            new("",
            [
                new(MarketText.ColIskLp, Value: LpValueService.Shown(v.IskPerLp)),
                new(PhoneText.LpMedian, Value: LpValueService.Shown(v.MedianIskPerLp)),
                new(MarketText.ColYourLp, Value: held > 0 ? $"{held:N0}" : "—", Under: held > 0 && v.IskPerLp > 0 ? IskText.Short(held * v.IskPerLp) : null),
            ], "figures"),
            days.Count > 1 ? new("", [], Chart: new([.. days.Select(d => new DateTimeOffset(DateTime.ParseExact(d.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeSpan.Zero))],
                [new(MarketText.ColIskLp, [.. days.Select(d => (double?)d.IskPerLp)]), new(PhoneText.LpMedian, [.. days.Select(d => (double?)d.MedianIskPerLp)])])) : null,
            v.BestTypeId > 0 ? new(PhoneText.LpBestOffer, [new(SdeNames.Type(v.BestTypeId, all.TypeNames.GetValueOrDefault(v.BestTypeId, "")), Value: LpValueService.Shown(v.BestIskPerLp), Picture: Say.Type(v.BestTypeId),
                Opens: string.Create(CultureInfo.InvariantCulture, $"items/{v.BestTypeId}"))]) : null,
            Say.Facts("", (PhoneText.LpOffers, $"{v.ValuedOffers:N0} / {v.TotalOffers:N0}"), (PhoneText.LpWorkedOut, v.ComputedAt == default ? null : Say.When(v.ComputedAt))),
        ]), Title: Called(all, v));
    }
}
