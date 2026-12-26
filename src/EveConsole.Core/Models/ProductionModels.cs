using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Models;

public class ProductionQueueEntry
{
    public int    TypeId   { get; set; }
    public string TypeName { get; set; } = "";
    /// <summary>
    /// ⚠️ Units are long everywhere in a plan. A Palatine Keepstar wants 1.35 billion Pyerite
    /// and rather more Tritanium; at int the totals rolled over and the grid showed
    /// -2,147,483,639 units at a cost of -8.2 quadrillion ISK. Anything counting units of an item
    /// has to reach the trillions.
    /// </summary>
    public long   Quantity { get; set; } = 1;
    public int    MeLevel  { get; set; } = 10;
}

public class PlanJob
{
    public int     OutputTypeId    { get; set; }
    public string  OutputTypeName  { get; set; } = "";

    /// <summary>The product as the Jobs tab shows it, in the interface language. OutputTypeName
    /// stays English: the Worklist reads it.</summary>
    public string  OutputDisplayName => PrintLabel.Name(OutputTypeId, OutputTypeName,
                                            IsScience ? PrintKind.Copy : PrintKind.None);

    public bool    IsReaction      { get; set; }
    public int     MeLevel         { get; set; }

    /// <summary>The blueprint or formula the job runs from.</summary>
    public int     BlueprintTypeId { get; set; }

    /// <summary>The park structure the job was planned in, and the item category its rigs were
    /// matched against — what the job's duration is worked out from. Null for a job planned in
    /// no structure.</summary>
    public IndyStructure? Structure { get; set; }
    public string  CategoryKey     { get; set; } = "";

    /// <summary>How long the job takes, all runs; null where the blueprint has no base time on
    /// record. See ProductionCalculatorService.ApplyDurationsAsync for what it assumes.</summary>
    public double? DurationSeconds { get; set; }
    public string  DurationText    => DurationSeconds is { } s ? PlanTime.Format(s) : "";
    public bool    HasDuration     => DurationSeconds is > 0;

    public long    QuantityNeeded  { get; set; }
    public int     QuantityPerRun  { get; set; }   // portion size from the SDE; single digits
    public long    Runs            { get; set; }

    /// <summary>
    /// Manufacturing or a reaction, or the science that makes a T2 copy: the invention job that
    /// turns out the copy a T2 job consumes, and the copy job that feeds it its T1 runs.
    /// </summary>
    public PlanJobKind Kind        { get; set; }
    public bool    IsInvention     => Kind == PlanJobKind.Invention;
    public bool    IsCopying       => Kind == PlanJobKind.Copying;
    public bool    IsScience       => IsInvention || IsCopying;
    public bool    ShowsMeLevel    => !IsScience;

    /// <summary>The odds and the copy a success makes; set on an invention job only.</summary>
    public PlanInvention? Invention { get; set; }

    /// <summary>
    /// What the job turns out. ⚠️ An invention job's is copy RUNS, and only on average: the
    /// attempts are whole, the successes are not. Rounded down here, so the count never promises
    /// a run that may not come; the leftover is valued at the exact mean (<see cref="LeftoverMean"/>),
    /// which is what keeps a plan's net cost on the build cost.
    /// </summary>
    public long    QuantityProduced => Invention is { } inv ? (long)Math.Floor(inv.ExpectedRuns) : Runs * QuantityPerRun;
    public long    Leftover         => QuantityProduced - QuantityNeeded;

    /// <summary>The leftover before rounding: an invention job's spare copy runs on average.</summary>
    public double  LeftoverMean     => Invention is { } inv ? Math.Max(0, inv.ExpectedRuns - QuantityNeeded) : Leftover;

    /// <summary>The Jobs tab's kind tag: invention's odds and decryptor, or copying.</summary>
    public string  KindDisplay => Invention is { } i
        ? string.Format(IndustryText.JobKindInvention, i.Chance, i.DecryptorTypeId > 0
              ? SdeNames.Type(i.DecryptorTypeId, i.DecryptorName) : IndustryText.CompareNoDecryptor)
        : IsCopying ? IndustryText.JobKindCopying : "";

    /// <summary>What a successful attempt makes: the invented copy's ME, TE and runs.</summary>
    public string  InventedCopyDisplay => Invention is { } i
        ? string.Format(IndustryText.InventedCopyOutput, i.Me, i.Te, i.RunsPerCopy) : "";

    public string  RunsDisplay     => string.Format(IsInvention ? IndustryText.FmtAttempts : IndustryText.FmtRuns, Runs);
    public string  ProducedDisplay => Invention is { } inv
        ? string.Format(IndustryText.FmtOutMeanRuns, inv.ExpectedRuns)
        : string.Format(IndustryText.FmtOut, QuantityProduced);
    public string  LeftoverDisplay => IsInvention
        ? string.Format(IndustryText.FmtLeftoverMean, LeftoverMean)
        : string.Format(IndustryText.FmtLeftover, Leftover);

    /// <summary>Packed volume of everything this job consumes, m ³.</summary>
    public double  InputVolume      { get; set; }

    /// <summary>Packed volume of what it produces, m ³.</summary>
    public double  OutputVolume     { get; set; }
    public string  StructureName   { get; set; } = "";
    public string  SystemName      { get; set; } = "";

    /// <summary>Real in-game facility this job's park structure is linked to, if the
    /// user has set one (Indy Parks → Actual facility). Null means stock here cannot
    /// be counted, which is reported as unknown rather than as everything missing.</summary>
    public long?   StationId       { get; set; }
    public string  StationName     { get; set; } = "";
    /// <summary>The system the facility sits in, so its name can open the map. Zero when the park
    /// structure names a system the SDE does not know — possible for a hand-typed entry.</summary>
    public int     SolarSystemId   { get; set; }

    /// <summary>The system as the Jobs tab shows it, in the interface language. SystemName stays
    /// the park's own English, which the cost index is looked up by.</summary>
    public string  SystemDisplayName => SdeNames.SolarSystem(SolarSystemId, SystemName);

    public string  StructureDisplay => StructureName.Length > 0 && SystemName.Length > 0
        ? $"{StructureName} @ {SystemName}"
        : StructureName.Length > 0 ? StructureName : SystemName;

    // ── Links on the Jobs tab ─────────────────────────────────────────────────
    //
    // The structure line reads "Name @ System". Both halves point somewhere: the facility at the
    // Structure Browser, the system at the map. Split here rather than in the view so the display
    // string and the two links cannot drift apart.
    public bool HasStationLink => StationId is > 0 && StructureName.Length > 0;
    public bool HasSystemLink  => SolarSystemId > 0 && SystemName.Length   > 0;
    public bool ShowStationPlain => StructureName.Length > 0 && !HasStationLink;
    public bool ShowSystemPlain  => SystemName.Length    > 0 && !HasSystemLink;
    /// <summary>Shown between the two only when both are present, so a job with one of them does
    /// not read as "Name @" or "@ System".</summary>
    public bool ShowAtSeparator => StructureName.Length > 0 && SystemName.Length > 0;

    public void OpenStation() => EveConsole.Services.EntityNavigator.Instance.Structure(StationId ?? 0);
    public void OpenSystem()  => EveConsole.Services.EntityNavigator.Instance.System(SolarSystemId);
    public List<PlanJobMaterial> Materials      { get; set; } = [];
    public List<int>             ChildTypeIds   { get; set; } = [];
    public List<int>             ParentTypeIds  { get; set; } = [];
    public bool    IsFinalProduct  { get; set; }
    public decimal MaterialCost    { get; set; }
    public decimal JobCost         { get; set; }

    // The part of JobCost the system cost index sets, kept so it can be worked out again for
    // another day's index without planning again (Indy Parks, Compare over time):
    // JobGross = Round(IndexWeight x index[CostIndexSystemId, CostIndexActivity]); the rest of
    // JobCost (facility tax, SCC surcharge) does not move with the index.
    public double  IndexWeight        { get; set; }   // estimated item value x structure role bonus
    public decimal JobGross           { get; set; }
    public int     CostIndexSystemId  { get; set; }   // 0: the structure's system is not known
    public string  CostIndexActivity  { get; set; } = "";

    // Material efficiency modifiers applied to this job (for UI debugging/verification)
    public double MeReductionPct { get; set; }   // e.g. 10.0 for ME10
    public double RigBonusPct    { get; set; }   // e.g. 4.18 for T1 ME rig in highsec
    public double RoleBonusPct   { get; set; }   // e.g. 1.0 for engineering complex
    public double CombinedFactor { get; set; }   // final multiplier = (1-me%)×(1-rig%)×(1-role%)
    public string ModifierDisplay => Invention is { } i
        ? string.Format(IndustryText.InventionModifiers, i.PerAttempt, i.Chance, i.RunsPerCopy, i.PerRun)
        : IsCopying
        ? IndustryText.CopyingModifiers
        : string.Format(IndustryText.JobModifiers, MeReductionPct, RigBonusPct, RoleBonusPct, CombinedFactor);
}

public enum PlanJobKind { Manufacturing, Reaction, Invention, Copying }

/// <summary>An invention job's odds and output, at all-V skills.</summary>
/// <param name="RunsPerCopy">Runs on the copy a success makes, the decryptor's included.</param>
/// <param name="Me">The invented copy's ME, and <paramref name="Te"/> its TE: 2 and 4 before the decryptor.</param>
/// <param name="ExpectedRuns">Copy runs the job's attempts make on average.</param>
/// <param name="PerAttempt">Datacores, decryptor, the T1 run and both fees.</param>
/// <param name="PerRun">A copy run's share, which is what the T2 job is charged for each run.</param>
public sealed record PlanInvention(
    double Chance, int RunsPerCopy, int Me, int Te, int DecryptorTypeId, string DecryptorName,
    double ExpectedRuns, decimal PerAttempt, decimal PerRun);

public class PlanJobMaterial
{
    public int     MaterialTypeId { get; set; }
    public string  TypeName       { get; set; } = "";

    /// <summary>Set on the line for the blueprint copy a job consumes: the blueprint's English
    /// name, which <see cref="TypeName"/> carries inside the copy's label. Null on a material.</summary>
    public string? BlueprintName  { get; set; }

    /// <summary>The line as the Jobs tab shows it, in the interface language, a copy's label and
    /// all. TypeName stays English: the shopping lists copy it for the game's multibuy.</summary>
    public string  DisplayName => BlueprintName is { } bp
        ? PrintLabel.Name(MaterialTypeId, bp, PrintKind.Copy)
        : SdeNames.Type(MaterialTypeId, TypeName);

    public int     BaseQtyPerRun  { get; set; }   // straight from the SDE recipe
    public long    EffQtyPerRun   { get; set; }
    public long    TotalQty       { get; set; }
    public bool    IsBought       { get; set; }
    public decimal UnitPrice      { get; set; }
    public decimal TotalCost      => IsBought ? TotalQty * UnitPrice : 0;
    /// <summary>Where the price came from, for a bought material.</summary>
    public PriceFrom PriceFrom    { get; set; }
    public string  Source         => IsBought ? PlanPriceText.Bought(PriceFrom) : IndustryText.SourceBuild;
    // Full formula string for UI debugging, e.g. "ceil(2,631 × 0.8536) = 2,247"
    public string  FormulaDisplay { get; set; } = "";

    // ── Stock at the job's station ───────────────────────────────────────────
    // Per job and independent of other jobs: two jobs in the same structure both
    // compare against the full pile, because the question here is "can I start this
    // one". The Raw Materials tab is where competing demand is summed.

    /// <summary>False when the job's park structure has no linked facility, so there
    /// is no station whose stock could be counted.</summary>
    public bool AvailabilityKnown { get; set; }

    /// <summary>Units of this material already at the job's station.</summary>
    public long Available         { get; set; }

    public long Missing => AvailabilityKnown ? Math.Max(0L, TotalQty - Available) : 0;

    /// <summary>Em dash when unknown — a blank cell reads as "none missing", which is
    /// the opposite of what an unlinked structure means.</summary>
    public string MissingDisplay => AvailabilityKnown ? Missing.ToString("N0") : "—";

    /// <summary>Orange only for a real shortfall. Zero and unknown stay muted so the
    /// colour means "act on this" rather than "this column exists".</summary>
    public string MissingColor => AvailabilityKnown && Missing > 0 ? "#e0902e" : "#555566";
}

/// <summary>
/// Raw material row. Notifies on the availability fields alone: the missing mode toggle
/// recomputes them in place on a plan that is already on screen, and reassigning the plan
/// to force a rebind would collapse the Jobs tree the user had expanded.
/// </summary>
public class PlanRawMaterial : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

    public int     TypeId    { get; set; }
    public string  TypeName  { get; set; } = "";

    /// <summary>The name the grid shows, in the interface language. TypeName stays English for
    /// the shopping lists and the export.</summary>
    public string  DisplayName => PrintLabel.Name(TypeId, TypeName, Print);

    /// <summary>A blueprint here is a copy — bought by the run, or invented: see PrintLabel.</summary>
    public PrintKind Print { get; set; }

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    public long    Quantity  { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalCost { get; set; }
    public PriceFrom PriceFrom { get; set; }
    public string  PriceFromText => PlanPriceText.Of(PriceFrom);
    public bool    IsTypedPrice  => PriceFrom == PriceFrom.Typed;

    /// <summary>The price being typed in for it, starting at the one it has.</summary>
    public decimal? PaidEntry { get => _paidEntry ?? UnitPrice; set => _paidEntry = value; }
    private decimal? _paidEntry;

    /// <summary>Packed volume of the whole quantity, m ³: what this line ships as.</summary>
    public double  Volume    { get; set; }

    /// <summary>Whole cubic metres once there are enough of them to read that way; a decimal or two
    /// below, so a line of a few small items does not read as nothing.</summary>
    public string  VolumeText => Volume >= 100 ? $"{Volume:N0} m³" : Volume >= 1 ? $"{Volume:N1} m³" : $"{Volume:N2} m³";

    // ── Availability ─────────────────────────────────────────────────────────
    // Unlike a job row, this is summed demand: every job needing this material
    // competes for the same stock. In station mode the sum is taken per structure —
    // ten jobs in one Raitaru draw on one pile — and the shortfalls are then added
    // up. In asset mode it is compared against everything owned, anywhere.

    private bool _availabilityKnown;
    private long _available;
    private long _missing;

    public bool AvailabilityKnown
    {
        get => _availabilityKnown;
        set
        {
            _availabilityKnown = value;
            Raise(nameof(AvailabilityKnown)); Raise(nameof(MissingDisplay)); Raise(nameof(MissingColor));
        }
    }

    public long Available
    {
        get => _available;
        set { _available = value; Raise(nameof(Available)); }
    }

    public long Missing
    {
        get => _missing;
        set { _missing = value; Raise(nameof(Missing)); Raise(nameof(MissingDisplay)); Raise(nameof(MissingColor)); }
    }

    public string MissingDisplay => AvailabilityKnown ? Missing.ToString("N0") : "—";
    public string MissingColor   => AvailabilityKnown && Missing > 0 ? "#e0902e" : "#555566";
}

public class PlanIntermediate
{
    public int     TypeId           { get; set; }
    public string  TypeName         { get; set; } = "";
    public string  DisplayName      => PrintLabel.Name(TypeId, TypeName, Print);

    /// <summary>An invention job's output is a copy of the T2 print: see PrintLabel.</summary>
    public PrintKind Print { get; set; }

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    public long    QuantityNeeded   { get; set; }
    public long    QuantityProduced { get; set; }
    public long    Leftover         { get; set; }

    /// <summary>One unit at its build value: the stored build cost, or the market price for an
    /// item with none.</summary>
    public decimal BuildUnitValue   { get; set; }
    public decimal ProducedValue    => QuantityProduced * BuildUnitValue;
    public decimal LeftoverValue    { get; set; }
}

public class PlanFinalProduct
{
    public int     TypeId            { get; set; }
    public string  TypeName          { get; set; } = "";
    public string  DisplayName       => SdeNames.Type(TypeId, TypeName);

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    public long    QuantityRequested { get; set; }
    public long    QuantityProduced  { get; set; }
    public int     MeLevel           { get; set; }
    public decimal TotalMaterialCost { get; set; }
    public decimal TotalJobCost      { get; set; }
    public decimal TotalCost         { get; set; }
    public decimal UnitCost          { get; set; }
    public decimal MarketUnitPrice   { get; set; }
    public decimal MarketTotalValue  { get; set; }
    /// <summary>See <see cref="ProductionPlan.SellingPct"/>.</summary>
    public decimal SellingPct        { get; set; }
    public decimal Profit            => MarketTotalValue * (1 - SellingPct / 100m) - TotalCost;
    public decimal ProfitMargin      => MarketTotalValue > 0 ? Profit / MarketTotalValue * 100m : 0m;
}

public class PlanLeftoverItem
{
    public int     TypeId    { get; set; }
    public string  TypeName  { get; set; } = "";
    public string  DisplayName => PrintLabel.Name(TypeId, TypeName, Print);

    /// <summary>A blueprint here is a copy — bought by the run, or invented: see PrintLabel.</summary>
    public PrintKind Print { get; set; }

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    public long    Quantity  { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalValue { get; set; }
    public string  Source    { get; set; } = "";
}

public class ProductionPlan
{
    public List<PlanJob>          AllJobs       { get; set; } = [];
    public List<int>              RootTypeIds   { get; set; } = [];
    public List<PlanRawMaterial>  RawMaterials  { get; set; } = [];
    public List<PlanIntermediate> Intermediates { get; set; } = [];
    public List<PlanFinalProduct> FinalProducts { get; set; } = [];
    public List<PlanLeftoverItem> Leftovers     { get; set; } = [];
    /// <summary>
    /// Items no category assignment covered. They were planned against the park's catch-all
    /// facility with no rig bonus rather than aborting the calculation, so the plan is
    /// complete but these figures carry no rig benefit they might be entitled to.
    /// </summary>
    public List<PlanItemNote> Warnings { get; set; } = [];

    /// <summary>
    /// Prices the plan had to reach back for, or could not find at all — at present, blueprint
    /// copies. The figures are in the totals either way; this says which of them are soft.
    ///
    /// <para>⚠️ Separate from <see cref="Warnings"/> on purpose. That list means one specific
    /// thing, and the header above it says so, so a second kind of warning posted into it would
    /// be announced to the user as something it is not.</para>
    /// </summary>
    public List<PlanItemNote> PricingWarnings { get; set; } = [];

    /// <summary>
    /// Blueprint copies a BPC-only item needs whose cost was left out because the user unticked
    /// "include BPC cost". The totals are without them; this says which.
    /// </summary>
    public List<PlanItemNote> SkippedBpcs { get; set; } = [];

    /// <summary>Every job's duration added up: the slot time the plan takes.</summary>
    public double  TotalJobSeconds      { get; set; }

    /// <summary>The longest chain of jobs that must run one after another, each waiting on the
    /// last: how soon the plan could finish with a slot for every job.</summary>
    public double  LongestChainSeconds  { get; set; }

    /// <summary>Percent of the market value that selling takes, off the profit alone: ⚠️ never in a cost, as how a thing will
    /// be sold isn't known when it is built, and a contract or a trade takes little or nothing. 0 until asked for.</summary>
    public decimal SellingPct { get; private set; }

    public void TakeOffSelling(decimal pct)
    {
        SellingPct = pct;
        foreach (var f in FinalProducts) f.SellingPct = pct;
    }

    public decimal TotalMarketValue => FinalProducts.Sum(f => f.MarketTotalValue);

    /// <summary>⚠️ Against the plan's net cost, not the products' own costs added up: a component
    /// two products share is in each one's cost in full, so their sum counts it twice.</summary>
    public decimal TotalProfit      => TotalMarketValue * (1 - SellingPct / 100m) - NetCost;
    public decimal TotalMargin      => TotalMarketValue > 0 ? TotalProfit / TotalMarketValue * 100m : 0m;

    /// <summary>What buying only what is missing would cost. Stock that isn't known counts as missing; see <see cref="CashIsUpperBound"/>.</summary>
    public decimal CashNeeded => RawMaterials.Sum(r => (r.AvailabilityKnown ? r.Missing : r.Quantity) * r.UnitPrice);

    /// <summary>Some material's stock isn't known, so it was counted as missing whole.</summary>
    public bool CashIsUpperBound => RawMaterials.Any(r => !r.AvailabilityKnown);

    /// <summary>The prices it was worked out at, by item; only for a plan calculated with its own choices.</summary>
    public Dictionary<int, PlanPrice> Prices { get; set; } = [];

    public decimal TotalRawMaterialCost { get; set; }

    /// <summary>Packed volume of everything on the shopping list, m ³. Intermediates are
    /// excluded — they are built on site, not hauled in.</summary>
    public double  TotalRawMaterialVolume { get; set; }
    public decimal TotalJobCost         { get; set; }
    public decimal TotalLeftoverValue   { get; set; }
    public decimal NetCost              { get; set; }
}

/// <summary>Where a price came from, as the calculator says it.</summary>
public static class PlanPriceText
{
    public static string Of(PriceFrom from) => from switch
    {
        PriceFrom.OwnPurchases => IndustryText.PriceFromOwn,
        PriceFrom.Typed        => IndustryText.PriceFromTyped,
        PriceFrom.Locked       => IndustryText.PriceFromLocked,
        _                      => IndustryText.PriceFromMarket,
    };

    /// <summary>"Buy", marked where the price is the plan's own and not today's.</summary>
    public static string Bought(PriceFrom from) =>
        from is PriceFrom.Typed or PriceFrom.Locked ? $"{IndustryText.SourceBuy} · {Of(from)}" : IndustryText.SourceBuy;
}

/// <summary>A job time as the calculator shows it: "2d 4h", "5h 30m", "45m".</summary>
public static class PlanTime
{
    public static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalDays >= 1 ? string.Format(IndustryText.FmtDaysHours, (int)t.TotalDays, t.Hours)
             : t.TotalHours >= 1 ? string.Format(IndustryText.FmtHoursMinutes, (int)t.TotalHours, t.Minutes)
             : string.Format(IndustryText.FmtMinutes, Math.Max(1, (int)Math.Ceiling(t.TotalMinutes)));
    }
}

/// <summary>
/// One sentence a plan says about one item — a warning, or a note on a price. The item is kept
/// apart from the sentence so each reader gets the name it needs: the Production Calculator shows
/// it in the interface language, and the error log, which the background build-cost pass writes
/// these to, keeps the English.
/// </summary>
public sealed class PlanItemNote(string format, int typeId, string typeName, params object[] rest)
{
    public int    TypeId   { get; } = typeId;
    public string TypeName { get; } = typeName;

    /// <summary>The sentence with the English name — for the log, and anything else that is not
    /// a screen.</summary>
    public string Text => string.Format(format, [TypeName, .. rest]);

    /// <summary>The sentence as the calculator shows it, with the name in the interface language.</summary>
    public string DisplayText => string.Format(format, [SdeNames.Type(TypeId, TypeName), .. rest]);

    public override string ToString() => Text;
}
