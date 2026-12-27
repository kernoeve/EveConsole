using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The production plans that are saved, and the one the calculator holds: what each costs at today's prices, what is still to be had for it, and its jobs.</summary>
public sealed class ProductionScreen(ProductionPlanStore plans, ProductionPlanner planner, IndyParkStore parks, AppPreferencesService settings, AppErrorLogger errors) : ICompanionScreen
{
    private const string Open = "open", ToGet = "get", Jobs = "jobs", Left = "left";

    public string Id   => "production";
    public string Name => ShellText.NavProductionCalc;
    public string Icon => "blueprint";
    public string Heading => ShellText.NavGroupIndustry;

    private readonly Slowly<PlannedPlan> _worked = new(TimeSpan.FromMinutes(10), "a production plan", errors);

    /// <summary>What stands in this PC's calculator, saved or not.</summary>
    private static PlanContent? InCalculator => ProductionPlanStore.Decode(UiState.Get(UiState.ProdCalcQueue)) is { Items.Count: > 0 } kept ? kept : null;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ask, ct).ConfigureAwait(false);

        var saved = await plans.ListAsync(ct).ConfigureAwait(false);
        return new(AppClock.UtcNow, Say.Filled(
        [
            new("", InCalculator is { } now ? [new(PhoneText.ProductionOpen, Items(now), Opens: $"production/{Open}")] : []),
            new(PhoneText.ProductionSaved, [.. saved.Select(p => new ScreenRow(p.Name, string.Format(PhoneText.ProductionSavedAt, Say.When(p.SavedAt)), IskText.Short(p.NetCost),
                IndustryText.KpiNetCost, Opens: string.Create(CultureInfo.InvariantCulture, $"production/{p.Id}")))]),
        ]), Find: "here", Empty: PhoneText.ProductionNone);
    }

    private static string Items(PlanContent content)
    {
        const int Named = 3;
        return Say.Dots([.. content.Items.Take(Named).Select(i => $"{i.Quantity:N0} × {SdeNames.Type(i.TypeId, i.Name)}"), content.Items.Count > Named ? $"+{content.Items.Count - Named:N0}" : null]);
    }

    private async Task<ScreenReply> OneAsync(string page, ScreenAsk ask, CancellationToken ct)
    {
        string title, which;
        PlanContent content;
        if (page == Open)
        {
            content = InCalculator ?? throw new GoneException();
            title   = PhoneText.ProductionOpen;
            which   = ProductionPlanStore.Encode(content);
        }
        else
        {
            if (!long.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || await plans.OpenAsync(id, ct).ConfigureAwait(false) is not { } named) throw new GoneException();
            content = named.Content;
            title   = named.Listed.Name;
            which   = string.Create(CultureInfo.InvariantCulture, $"{id} {named.Listed.Revision}");
        }

        var all  = await parks.ListAsync(ct).ConfigureAwait(false);
        var park = all.Find(p => p.Id == content.ParkId) ?? all.Find(p => p.IsDefault) ?? all.FirstOrDefault();
        if (park is null) return new(AppClock.UtcNow, [], Title: title, Empty: PhoneText.ProductionNoPark);

        var byStation = settings.Get(ProductionPlanner.MissingByStation);
        var (made, at, isMaking) = await _worked.GetAsync(string.Create(CultureInfo.InvariantCulture, $"{park.Id} {byStation} {which}"),
            () => planner.PlanAsync(content, park.Id, byStation ? ProductionCalculatorService.MissingMode.Station : ProductionCalculatorService.MissingMode.Assets), ask.Fresh, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (made is null) return new(at, [], Title: title, Empty: isMaking ? PhoneText.WorkingOut : PhoneText.WorkingOutFailed, MoreSoon: isMaking);

        var show = ask.Show is Jobs or Left ? ask.Show : ToGet;
        var plan = made.Plan;
        return Say.Listed(new(at, Say.Filled(show == ToGet ? [Figures(plan), Products(plan)] : []), Title: title, Show: show, Find: "here", Empty: PhoneText.ProductionNothing, MoreSoon: isMaking,
                Choices:
                [
                    new(ToGet, Say.Count(IndustryText.TabRawMaterials, plan.RawMaterials.Count)), new(Jobs, Say.Count(IndustryText.TabJobs, plan.AllJobs.Count)), new(Left, Say.Count(IndustryText.TabLeftovers, plan.Leftovers.Count)),
                ],
                Note: Say.Lines(park.Name, made.CantBuild.Count > 0 ? string.Format(IndustryText.PlanCantBuild, string.Join(", ", made.CantBuild)) : null, plan.CashIsUpperBound ? IndustryText.CashUpperBound : null)),
            show switch { Jobs => plan.AllJobs.Select(Row), Left => plan.Leftovers.OrderByDescending(l => l.TotalValue).Select(Row), _ => plan.RawMaterials.OrderByDescending(Short).Select(Row) }, r => r, show == ToGet ? IndustryText.TabRawMaterials : "");
    }

    private static ScreenSection Figures(ProductionPlan p) => new("",
    [
        new(IndustryText.KpiNetCost, Value: IskText.Short(p.NetCost)), new(IndustryText.KpiProfit, Value: p.TotalMarketValue > 0 ? IskText.Short(p.TotalProfit) : "—", Tone: p.TotalProfit < 0 ? "bad" : null),
        new(PhoneText.ProductionCash, Value: IskText.Short(p.CashNeeded)), new(IndustryText.KpiRawVolume, Value: Say.Volume(p.TotalRawMaterialVolume) ?? "—"),
    ], "figures");

    private static ScreenSection Products(ProductionPlan p) => new(PhoneText.ProductionMakes,
    [
        .. p.FinalProducts.Select(f => new ScreenRow(f.DisplayName, $"× {f.QuantityProduced:N0}", IskText.Short(f.TotalCost), f.MarketTotalValue > 0 ? $"{f.ProfitMargin:N1}%" : null, Tone: f.MarketTotalValue > 0 && f.Profit < 0 ? "bad" : null,
            Picture: Say.Type(f.TypeId), More: Say.Filled(Say.Facts("", (IndustryText.ColUnitCost, IskText.Price((double)f.UnitCost)), (IndustryText.ColMarketUnit, IskText.Price((double)f.MarketUnitPrice)), (IndustryText.ColMatCost, IskText.Short(f.TotalMaterialCost)),
                (IndustryText.ColJobCost, IskText.Short(f.TotalJobCost)), (IndustryText.ColProfit, IskText.Short(f.Profit)), (IndustryText.ColMe, $"{f.MeLevel:N0}"))))),
    ]);

    /// <summary>What is still to be bought of it, in ISK: that comes first.</summary>
    private static decimal Short(PlanRawMaterial m) => (m.AvailabilityKnown ? m.Missing : m.Quantity) * m.UnitPrice;

    private static ScreenRow Row(PlanRawMaterial m) => new(m.DisplayName, null, $"{m.Quantity:N0}", m.AvailabilityKnown && m.Missing > 0 ? string.Format(PhoneText.ProductionMissing, m.Missing) : null,
        !m.AvailabilityKnown ? null : m.Missing > 0 ? "warn" : "good", Say.Type(m.TypeId, m.Print), More: Say.Filled(Say.Facts("", (IndustryText.ColNeeded, $"{m.Quantity:N0}"), (IndustryText.ColOnHand, m.AvailabilityKnown ? $"{m.Available:N0}" : null),
            (IndustryText.ColMissing, m.MissingDisplay), (IndustryText.ColUnitPrice, IskText.Price((double)m.UnitPrice)), (IndustryText.ColTotalCost, IskText.Short(m.TotalCost)), (IndustryText.ColVolume, m.VolumeText))));

    private static ScreenRow Row(PlanJob j) => new(j.OutputDisplayName, Say.Lines(j.KindDisplay, Say.Dots(j.StructureName, j.SystemName)), string.Format(PhoneText.ProductionRuns, j.Runs), j.DurationText.Length > 0 ? j.DurationText : null,
        Picture: Say.Type(j.OutputTypeId, j.IsScience ? PrintKind.Copy : PrintKind.None));

    private static ScreenRow Row(PlanLeftoverItem l) => new(l.DisplayName, null, $"{l.Quantity:N0}", IskText.Short(l.TotalValue), Picture: Say.Type(l.TypeId, l.Print));
}
