using System.Collections.ObjectModel;
using EveConsole.Themes;
using System.Reactive;
using System.Reactive.Linq;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Models;
using EveConsole.Services;
using static EveConsole.Services.CorpActivityService;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
using SkiaSharp;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── Shared period option ──────────────────────────────────────────────────────

public record ChartPeriodOption(string Label, int Days)
{
    public override string ToString() => Label;
}

// ── Row view-models ───────────────────────────────────────────────────────────

public sealed class CorpWalletMonthRowVm
{
    public string Month            { get; }
    public string RattingTaxText   { get; }
    public string MiningTaxText    { get; }
    public string DonationsText    { get; }
    public string IndustryTaxText  { get; }
    public string ContractIncText  { get; }
    public string MarketIncText    { get; }
    public string OtherIncText     { get; }
    public string TotalIncText     { get; }
    public string MarketExpText       { get; }
    public string ContractExpText     { get; }
    public string AcctWithdrawText    { get; }
    public string ProjectPayoutsText  { get; }
    public string OtherExpText        { get; }
    public string TotalExpText        { get; }

    public CorpWalletMonthRowVm(WalletMonthRow r)
    {
        Month                = r.Month;
        RattingTaxText       = IskText.ShortOrDash(r.RattingTax);
        MiningTaxText        = IskText.ShortOrDash(r.MiningTax);
        DonationsText        = IskText.ShortOrDash(r.Donations);
        IndustryTaxText      = IskText.ShortOrDash(r.IndustryTax);
        ContractIncText      = IskText.ShortOrDash(r.ContractIncome);
        MarketIncText        = IskText.ShortOrDash(r.MarketIncome);
        OtherIncText         = IskText.ShortOrDash(r.OtherIncome);
        TotalIncText         = IskText.ShortOrDash(r.TotalIncome);
        MarketExpText        = IskText.ShortOrDash(r.MarketExpense);
        ContractExpText      = IskText.ShortOrDash(r.ContractExpense);
        AcctWithdrawText     = IskText.ShortOrDash(r.AccountWithdraw);
        ProjectPayoutsText   = IskText.ShortOrDash(r.ProjectPayouts);
        OtherExpText         = IskText.ShortOrDash(r.OtherExpense);
        TotalExpText         = IskText.ShortOrDash(r.TotalExpense);
    }
}

public sealed class CorpTopPlayerRowVm
{
    public int    Rank          { get; }
    public string CharacterName { get; }
    public string AmountText    { get; }
    public string PercentText   { get; }   // share of the category total

    public long CharacterId { get; }
    public bool HasCharacterLink => CharacterId > 0 && CharacterName.Length > 0;
    public void OpenCharacter() => EntityNavigator.Instance.Entity(EntityKind.Pilot, CharacterId);

    public CorpTopPlayerRowVm(int rank, string name, decimal amount, bool isCount = false,
                              double percent = 0, long characterId = 0)
    {
        Rank          = rank;
        CharacterId   = characterId;
        CharacterName = name;
        AmountText    = isCount ? amount.ToString("N0")
                      : amount >= 1_000_000_000m ? $"{amount / 1_000_000_000m:F2}B"
                      : amount >= 1_000_000m     ? $"{amount / 1_000_000m:F2}M"
                      : amount >= 1_000m         ? $"{amount / 1_000m:F1}K"
                      : amount.ToString("N0");
        PercentText   = $"{percent:F1}%";
    }
}

public sealed class CorpKillCharRowVm
{
    public string CharacterName { get; }
    public string KillsText     { get; }
    public string LossesText    { get; }
    public int    KillsRaw      { get; }
    public int    LossesRaw     { get; }

    public long CharacterId { get; }
    public bool HasCharacterLink => CharacterId > 0 && CharacterName.Length > 0;
    public void OpenCharacter() => EntityNavigator.Instance.Entity(EntityKind.Pilot, CharacterId);

    public CorpKillCharRowVm(KillCharRow r, string name)
    {
        CharacterId   = r.CharacterId;
        CharacterName = name;
        KillsRaw      = r.Kills;
        LossesRaw     = r.Losses;
        KillsText     = r.Kills.ToString("N0");
        LossesText    = r.Losses.ToString("N0");
    }
}

public sealed class MonthlyActivityRowVm
{
    public string Month            { get; }
    public string TotalIncomeText  { get; }
    public string TotalExpenseText { get; }
    public string RattingTaxText   { get; }
    public string IndustryTaxText  { get; }
    public string ProjPayoutsText  { get; }
    public string UnitsMinedText   { get; }
    public string MinedValueText   { get; }
    public string KillsText          { get; }
    public string LossesText         { get; }
    public string PlayersActiveText  { get; }
    public string IskEffText         { get; }
    public decimal TotalIncomeRaw  { get; }
    public decimal TotalExpenseRaw { get; }
    public decimal RattingTaxRaw   { get; }
    public decimal IndustryTaxRaw  { get; }
    public decimal ProjPayoutsRaw  { get; }
    public long   UnitsMinedRaw    { get; }
    public decimal MinedValueRaw   { get; }
    public int    KillsRaw         { get; }
    public int    LossesRaw        { get; }
    public int    PlayersActiveRaw { get; }

    /// <summary>
    /// ⚠️ -1 when the month has no answer, not 0. This is what the column sorts on, and a
    /// month with no fighting sorted among the 0% ones would put "we lost everything" and
    /// "nothing happened" side by side.
    /// </summary>
    public double IskEffRaw        { get; }

    public MonthlyActivityRowVm(MonthlyActivityRow r)
    {
        Month             = r.Month;
        TotalIncomeRaw    = r.TotalIncome;
        TotalExpenseRaw   = r.TotalExpense;
        RattingTaxRaw     = r.RattingTax;
        IndustryTaxRaw    = r.IndustryTax;
        ProjPayoutsRaw    = r.ProjectPayouts;
        UnitsMinedRaw     = r.UnitsMined;
        MinedValueRaw     = r.MinedValue;
        KillsRaw          = r.Kills;
        LossesRaw         = r.Losses;
        PlayersActiveRaw  = r.PlayersActive;
        TotalIncomeText   = IskText.ShortOrDash(r.TotalIncome);
        TotalExpenseText  = IskText.ShortOrDash(r.TotalExpense);
        RattingTaxText    = IskText.ShortOrDash(r.RattingTax);
        IndustryTaxText   = IskText.ShortOrDash(r.IndustryTax);
        ProjPayoutsText   = IskText.ShortOrDash(r.ProjectPayouts);
        UnitsMinedText    = r.UnitsMined.ToString("N0");
        MinedValueText    = IskText.ShortOrDash(r.MinedValue);
        KillsText         = r.Kills.ToString("N0");
        LossesText        = r.Losses.ToString("N0");
        PlayersActiveText = r.PlayersActive > 0 ? r.PlayersActive.ToString("N0") : "—";
        IskEffRaw         = r.IskEfficiency ?? -1;
        IskEffText        = r.IskEfficiency is double e ? $"{e:F1}%" : "—";
    }
}

public record ProjectFieldVm(string Label, string Value);

public sealed class ProjectContributorVm
{
    public int    Rank          { get; }
    public string CharacterName { get; }
    public string Contributed   { get; }
    public string PercentText   { get; }
    public string PayoutText    { get; }

    public long CharacterId { get; }
    public bool HasCharacterLink => CharacterId > 0 && CharacterName.Length > 0;
    public void OpenCharacter() => EntityNavigator.Instance.Entity(EntityKind.Pilot, CharacterId);

    public ProjectContributorVm(int rank, string name, string contributed, string percent,
                                string payout, long characterId = 0)
    {
        Rank          = rank;
        CharacterId   = characterId;
        CharacterName = name;
        Contributed   = contributed;
        PercentText   = percent;
        PayoutText    = payout;
    }
}

public sealed class CorpProjectRowVm
{
    public CorpProject Source    { get; }
    public string Name           { get; }
    public string State          { get; }
    public string ConfigType     { get; }
    public string Career         { get; }
    public string ProgressText   { get; }
    public string RemainingRewardText { get; }
    public string CreatorText    { get; }
    public string CreatedText    { get; }
    public string CompletedText  { get; }

    /// <summary>Who set the project up, in the entity browser. Nullable on the entity, and a
    /// project imported before the id was captured has a name without one.</summary>
    public long CreatorId { get; }
    public bool HasCreatorLink => CreatorId > 0 && CreatorText.Length > 0;
    public void OpenCreator() => EntityNavigator.Instance.Entity(EntityKind.Pilot, CreatorId);

    /// <summary>A project's state as shown; ESI's own word for one not listed.</summary>
    private static string StateLabel(string state) => state.ToLowerInvariant() switch
    {
        "active"    => CorpText.ProjectStateActive,
        "closed"    => CorpText.ProjectStateClosed,
        "completed" => CorpText.ProjectStateCompleted,
        "expired"   => CorpText.ProjectStateExpired,
        "deleted"   => CorpText.ProjectStateDeleted,
        _           => state,
    };

    private static string CareerLabel(string? career) => (career ?? "").Replace("_", "", StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "explorer"         => CorpText.CareerExplorer,
        "industrialist"    => CorpText.CareerIndustrialist,
        "enforcer"         => CorpText.CareerEnforcer,
        "soldieroffortune" => CorpText.CareerSoldierOfFortune,
        _                  => career ?? "",
    };

    public CorpProjectRowVm(CorpProject p)
    {
        Source     = p;
        CreatorId  = p.CreatorId ?? 0;
        Name       = p.Name;
        State      = StateLabel(p.State);
        ConfigType = CorpActivityViewModel.FormatConfigType(p.ConfigType);
        Career     = CareerLabel(p.Career);

        double pct = p.ProgressDesired > 0
            ? (double)p.ProgressCurrent / p.ProgressDesired * 100.0
            : 0;
        ProgressText = $"{p.ProgressCurrent:N0} / {p.ProgressDesired:N0} ({pct:F0}%)";

        RemainingRewardText = p.RewardRemaining >= 1_000_000_000 ? $"{p.RewardRemaining / 1_000_000_000d:F2}B"
                            : p.RewardRemaining >= 1_000_000     ? $"{p.RewardRemaining / 1_000_000d:F1}M"
                            : p.RewardRemaining > 0              ? $"{p.RewardRemaining:N0}"
                            : "—";

        CreatorText   = p.CreatorName;
        CreatedText   = p.Created.HasValue
            ? p.Created.Value.UtcDateTime.ToString("yyyy-MM-dd") : "—";
        CompletedText = p.LastModified.UtcDateTime.ToString("yyyy-MM-dd");
    }
}

public sealed class StandingProjectRowVm
{
    public long   DbId              { get; }
    public string TypeDisplay       { get; }
    public string DescriptionText   { get; }

    /// <summary>
    /// The whole row in one line, for the Overview panel.
    ///
    /// <para>⚠️ Panel only. The Corp Activity grid has Type, Description and Location as
    /// their own sortable columns and must keep them; the panel shows one column and was
    /// built when every project was a delivery, so it printed a bare item name and left the
    /// reader unable to tell a delivery from a destroy-NPC row.</para>
    ///
    /// <para>Shaped by StandingProjectReport, which a scheduled post prints from too.</para>
    /// </summary>
    public string SummaryText { get; }
    public string LocationText      { get; }
    public string ProjectStatusText { get; }
    public string ProjectStatusColor { get; }
    public int    SeverityRank       { get; }
    public string RemainingText        { get; }
    public string RemainingPayoutText  { get; }
    public string RemainingPercentText { get; }
    public bool   IsLowRemaining       { get; }   // < 10% of the target left
    public IBrush RemainingColor       { get; }
    public bool   IsDeliverItem       { get; }
    public int?   ItemTypeId          { get; }
    public string ItemTypeName        { get; }

    /// <summary>
    /// The item a delivery project asks for, opened in the Item Browser.
    ///
    /// <para>⚠️ It hangs off <see cref="DescriptionText"/> rather than the location column: for a
    /// delivery the description <i>is</i> the item (TargetDisplay = ItemTypeName) and the
    /// location is the station it goes to. Only some project types name an item at all, so a row
    /// without one renders as plain text instead of a link that goes nowhere.</para>
    /// </summary>
    public bool HasItemLink => ItemTypeId is > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(ItemTypeId ?? 0);

    /// <summary>The delivery destination. Only the deliver-item projects have one — a destroy-NPC
    /// project's location names a region or constellation, which is not a place with a page.</summary>
    public long LocationId    { get; }
    public bool LocationIsNpc { get; }
    public bool HasLocationLink => LocationId > 0 && LocationText.Length > 0;

    public void OpenLocation()
    {
        if (LocationIsNpc) EntityNavigator.Instance.Entity(EntityKind.Station, LocationId);
        else               EntityNavigator.Instance.Structure(LocationId);
    }

    public ReactiveCommand<Unit, Unit> EditCommand   { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }

    public StandingProjectRowVm(
        StandingProjectGridRow row,
        Action<long> onEdit,
        Action<long> onDelete)
    {
        // The row as this screen reads it: the item, the system, an ADM rule's region or
        // constellation and a delivery's NPC station in the interface language.
        // ⚠️ Only the words: the row itself is what the scheduled posts print, and ItemTypeName
        // below stays English because the Item Browser is opened with it.
        var shown = row with
        {
            TargetDisplay = row.TargetShown.Length > 0 ? row.TargetShown
                          : row.ItemTypeId is int item ? SdeNames.Type(item, row.TargetDisplay)
                          // A system named outright, rather than one an ADM rule picked.
                          : row.ExpandedSystemId is int named && row.DestDisplay.Length == 0
                              ? SdeNames.SolarSystem(named, row.TargetDisplay)
                          : row.TargetDisplay,
            // The system an ADM rule picked, or where a delivery goes: an NPC station, or a
            // player structure, which is its owner's name and which Location leaves be.
            DestDisplay   = row.ItemTypeId is null && row.ExpandedSystemId is int picked && row.DestDisplay.Length > 0
                              ? SdeNames.SolarSystem(picked, row.DestDisplay)
                          : row.StationId is long station && row.DestDisplay.Length > 0
                              ? SdeNames.Location(station, row.DestDisplay)
                          : row.DestDisplay,
        };

        DbId            = row.DbId;
        TypeDisplay     = row.TypeDisplay;
        DescriptionText = shown.TargetDisplay;
        LocationText    = shown.DestDisplay;

        SummaryText = StandingProjectReport.Summary(shown);
        LocationId      = row.StationId ?? 0;
        LocationIsNpc   = row.StationIsNpc;

        // Less than 10% of the target left — flag the near-complete (often stuck) projects in orange.
        IsLowRemaining = row.RemainingPercentValue >= 0 && row.RemainingPercentValue < 10.0;

        // ⚠️ Every status this can be given, or the default swallows it. The zero-systems case
        // was split into three — the ADM read failed, the scope expands to nothing, or every
        // system is healthy — and the two new ones fell through to "project not active" here,
        // in red, which is the one thing none of them means.
        string statusColor = row.MatchStatus switch
        {
            "matched"     => "#6aaa88",
            "all_healthy" => "#888899",
            "no_systems"  => "#888899",
            "no_adm"      => "#e0902e",
            "no_office"   => "#e0902e",
            _             => "#cc4444",
        };
        ProjectStatusText = row.MatchStatus switch
        {
            "matched"     => row.MatchedName,
            "all_healthy" => CorpText.StatusNoSystemsBelowMinAdm,
            "no_systems"  => CorpText.StatusScopeNoSystems,
            "no_adm"      => row.StatusNote.Length > 0
                                 ? string.Format(CorpText.StatusSovUnavailableNote, row.StatusNote)
                                 : CorpText.StatusSovUnavailable,

            // ⚠️ Not "not active". A delivery destination is named as an office, and the
            // office-to-station lookup comes from corp assets; while that is missing the row
            // can be neither matched nor ruled out. Calling it inactive was a claim about the
            // project made out of a gap in our own data.
            "no_office"   => row.StatusNote.Length > 0
                                 ? string.Format(CorpText.StatusOfficeUnavailableNote, row.StatusNote)
                                 : CorpText.StatusOfficeUnavailableLoading,
            _             => CorpText.StatusProjectNotActive,
        };
        ProjectStatusColor = IsLowRemaining ? "#e0902e" : statusColor;

        // Sort key tracking the colour above — red, then orange, then grey, then green.
        // Low-remaining wins because that is what the colour shows, even on a row whose
        // match status would otherwise be red.
        SeverityRank = IsLowRemaining
            ? 1
            : row.MatchStatus switch
            {
                "matched"     => 3,   // green
                "all_healthy" => 2,   // grey — the rule selects nothing today, and should not
                "no_systems"  => 2,   // grey
                "no_adm"      => 1,   // orange — a fault, above healthy but below a real gap
                "no_office"   => 1,   // orange — our data is missing, not their project
                _             => 0,   // red — project not active
            };

        RemainingText        = row.RemainingText;
        RemainingPayoutText  = row.RemainingPayoutText;
        RemainingPercentText = row.RemainingPercentText;
        RemainingColor       = IsLowRemaining ? Palette.Warn : Palette.TextPrimary;
        IsDeliverItem       = row.ItemTypeId.HasValue;
        ItemTypeId          = row.ItemTypeId;
        ItemTypeName        = row.ItemTypeName;
        EditCommand         = ReactiveCommand.Create(() => onEdit(row.DbId));
        DeleteCommand = ReactiveCommand.Create(() => onDelete(row.DbId));
    }
}

public record MiningMonthOption(int Year, int Month)
{
    public override string ToString() => $"{Year}-{Month:D2}";
}

public record Top10MonthOption(int Number, string Name)
{
    public override string ToString() => Name;
}

public sealed class MiningLedgerRowVm
{
    public string Date                 { get; }
    public string CharacterName        { get; }
    public string TypeName             { get; }
    public string QuantityText         { get; }
    public long   Quantity             { get; }
    public double ReprocessedValue     { get; }
    public string ReprocessedValueText { get; }

    // Both names on this row point at something: the miner at their entity page, the ore at the
    // Item Browser. See EntityLinks for why these are plain methods rather than commands.
    public long CharacterId { get; }
    public int  TypeId      { get; }
    public bool HasCharacterLink => CharacterId > 0 && CharacterName.Length > 0;
    public bool HasTypeLink      => TypeId      > 0 && TypeName.Length      > 0;
    public void OpenCharacter() => EntityNavigator.Instance.Entity(EntityKind.Pilot, CharacterId);
    public void OpenType()      => EntityNavigator.Instance.Item(TypeId);

    public MiningLedgerRowVm(MiningLedgerRow r)
    {
        Date                 = r.Date;
        CharacterName        = r.CharacterName;
        CharacterId          = r.CharacterId;
        TypeId               = r.TypeId;
        // The ore in the interface language; the column sorts and copies what it shows, and the
        // link goes by TypeId.
        TypeName             = SdeNames.Type(r.TypeId, r.TypeName);
        Quantity             = r.Quantity;
        QuantityText         = r.Quantity.ToString("N0");
        ReprocessedValue     = r.ReprocessedValue;
        ReprocessedValueText = r.ReprocessedValue > 0
            ? IskText.Short((decimal)r.ReprocessedValue)
            : "";
    }
}

/// <summary>
/// One line of the Monthly Summary. Section headers are the same type with IsHeader set,
/// so the grid and the clipboard export walk a single ordered list rather than each
/// re-deriving the layout.
/// </summary>
public sealed class MonthSummaryLineVm
{
    public string Label   { get; init; } = "";
    public string Value   { get; init; } = "";
    /// <summary>Absolute movement against the previous month, signed and formatted.</summary>
    public string Change  { get; init; } = "";
    /// <summary>The same movement as a percentage. Empty when the previous month was zero,
    /// where a percentage would be meaningless rather than merely large.</summary>
    public string Percent { get; init; } = "";
    public bool   IsHeader { get; init; }

    /// <summary>A summing line. Carried so the export can rule it off from the rows it adds up
    /// — the report decides which lines those are, and this is only the trip through the grid.</summary>
    public bool   IsTotal  { get; init; }
    /// <summary>Set only where the sign carries meaning — net position, efficiency.</summary>
    /// <summary>
    /// The colour as the EXPORT wants it: a hex code, because the monthly summary is also posted
    /// as EVE mail, where that is the only thing a colour can be.
    /// </summary>
    public string ValueColor { get; init; } = "#ccccdd";

    /// <summary>
    /// The same meaning as a themed brush, for the grid.
    ///
    /// <para>⚠️ The row carries both, and that is the point. Retyping ValueColor was the obvious
    /// move and it cannot work: the identical property feeds a text export whose record takes a
    /// string, so one of the two consumers would always be handed the wrong thing. The export
    /// never sees this one, and the grid never sees the hex.</para>
    ///
    /// <para>The export writes exactly three colours, and they are the three meanings the summary
    /// has: a figure that went up, one that went down, and one that is just a figure.</para>
    /// </summary>
    public IBrush ValueBrush => ValueColor.ToLowerInvariant() switch
    {
        "#70ad47" => Palette.Good,
        "#cc6666" => Palette.Bad,
        _          => Palette.TextPrimary,
    };

    public bool   IsValue    => !IsHeader;
    public string ChangeColor => Change.StartsWith('+') ? "#70ad47"
                              : Change.StartsWith('-')  ? "#cc6666"
                              : "#666677";
}

public sealed class TaxPayerRowVm
{
    public int    Rank   { get; }
    public string Name   { get; }
    public string Amount { get; }
    /// <summary>Sort key for the Amount column. The displayed value is abbreviated
    /// ("1.2B", "950.0M"), so sorting on it puts 950M above 1.2B alphabetically.</summary>
    public decimal AmountRaw { get; }

    /// <summary>Who paid. A tax payer is normally a pilot, but the id decides — a corporation can
    /// appear here too.</summary>
    public long EntityId { get; }
    public bool HasEntityLink => EntityId > 0 && Name.Length > 0;
    public void OpenEntity() => EntityNavigator.Instance.Entity(EntityLinks.KindOf(EntityId), EntityId);

    public TaxPayerRowVm(TaxPayerRow r)
    {
        EntityId  = r.EntityId;
        Rank      = r.Rank;
        Name      = r.Name;
        AmountRaw = r.Amount;
        Amount    = IskText.Short(r.Amount);
    }
}

/// <summary>
/// One entry in a detail grid's type filter. RefType is null for "All types".
/// </summary>
public sealed record RefTypeChoice(string? RefType, string Label)
{
    public override string ToString() => Label;
}

public sealed class WalletDetailRowVm
{
    /// <summary>
    /// ⚠️ The sort key, and why the column binds text but sorts on this. Date and time used to
    /// be two columns of formatted text; sorting on the time string ordered 23:59 above 00:01
    /// regardless of the day, so the grid could not be put in chronological order at all.
    /// </summary>
    public DateTimeOffset When { get; }
    public string WhenText   { get; }
    public string TypeName   { get; }
    public string Name       { get; }
    public string AmountText { get; }
    public string ReasonText { get; }
    /// <summary>Sort key for the Amount column — see TaxPayerRowVm.AmountRaw.</summary>
    public decimal AmountRaw { get; }

    /// <summary>The other party to the transaction. Could be a character or a corporation — a
    /// donation from a corp wallet is as common as one from a pilot — so the kind is inferred
    /// from the id range rather than assumed.</summary>
    public long PartyId { get; }
    public bool HasPartyLink => PartyId > 0 && Name.Length > 0;
    public void OpenParty() => EntityNavigator.Instance.Entity(EntityLinks.KindOf(PartyId), PartyId);

    /// <summary>The other party as the name cache holds it, in English. <see cref="Name"/> is
    /// what the grid shows — an NPC's in the interface language — and the name filter looks at
    /// both, since names get pasted from outside the game in English.</summary>
    internal string EnglishName { get; }

    public WalletDetailRowVm(WalletDetailRow r)
    {
        PartyId    = r.PartyId;
        When       = r.Date;
        WhenText   = r.Date.UtcDateTime.ToString("yyyy-MM-dd HH:mm");
        TypeName   = CorpActivityViewModel.FormatRefType(r.RefType);
        EnglishName = r.PartyName;
        // CONCORD paying out a bounty, an agent a mission reward: the other party is an NPC as
        // often as a player, and an NPC is named in the interface language.
        Name       = EntityLinks.ShownName(r.PartyId, r.PartyName);
        AmountRaw  = r.Amount;
        AmountText = IskText.Short(r.Amount);
        ReasonText = r.Reason;
    }
}

public sealed class WalletTypeRowVm
{
    public string  TypeName   { get; }
    public string  CountText  { get; }
    public string  AmountText { get; }
    public decimal AmountRaw  { get; }
    /// <summary>Sort key for the Count column — "1,234" sorts before "9" as text.</summary>
    public int     CountRaw   { get; }

    public WalletTypeRowVm(WalletTypeRow r)
    {
        TypeName   = CorpActivityViewModel.FormatRefType(r.RefType);
        CountRaw   = r.Count;
        CountText  = r.Count.ToString("N0");
        AmountRaw  = r.Amount;
        AmountText = IskText.Short(r.Amount);
    }
}

public sealed class Activity24hPlayerRowVm
{
    public string Name      { get; }
    public string ValueText { get; }
    /// <summary>Sort key for the Value column — see TaxPayerRowVm.AmountRaw.</summary>
    public decimal ValueRaw { get; }

    public long CharacterId { get; }
    public bool HasCharacterLink => CharacterId > 0 && Name.Length > 0;
    public void OpenCharacter() => EntityNavigator.Instance.Entity(EntityKind.Pilot, CharacterId);

    public Activity24hPlayerRowVm(Activity24hPlayerRow r)
    {
        CharacterId = r.CharacterId;
        Name      = r.CharacterName;
        ValueRaw  = r.Value;
        ValueText = IskText.Short(r.Value);
    }
}

public sealed class Activity24hKillRowVm : ReactiveObject
{
    private readonly int  _victimShipTypeId;
    private readonly int  _solarSystemId;
    private readonly int  _regionId;
    private readonly long _victimCharId;
    private readonly long _victimCorpId;
    private readonly long _victimAllianceId;
    private readonly long _fbCharId;
    private readonly long _fbCorpId;
    private readonly long _fbAllianceId;

    // ── Every name on the row is a way in ─────────────────────────────────────
    //
    // Six links: pilot, corporation and alliance, for the victim and for the final blow — the same
    // set the Killmail tool offers on the same row. An id of zero means the killmail had no such
    // party rather than that we failed to resolve one: a structure kill has no victim pilot, and
    // plenty of pilots have no alliance. Those render as plain text instead of a dead link.
    public bool HasVictimLink         => _victimCharId     > 0 && VictimName.Length     > 0;
    public bool HasVictimCorpLink     => _victimCorpId     > 0 && VictimCorp.Length     > 0;
    public bool HasVictimAllianceLink => _victimAllianceId > 0 && VictimAlliance.Length > 0;
    public bool HasFbLink             => _fbCharId         > 0 && FbName.Length         > 0;
    public bool HasFbCorpLink         => _fbCorpId         > 0 && FbCorp.Length         > 0;
    public bool HasFbAllianceLink     => _fbAllianceId     > 0 && FbAlliance.Length     > 0;

    // The other half of each pair. A cell shows the link or the plain name, never both — and
    // sometimes neither, since an alliance line disappears entirely for a pilot without one.
    // ⚠️ Its own flag rather than "not linked": "not linked" is also true of the empty case, and
    // there the plain text has to stay hidden too.
    public bool ShowVictimPlain         => VictimName.Length     > 0 && !HasVictimLink;
    public bool ShowVictimCorpPlain     => VictimCorp.Length     > 0 && !HasVictimCorpLink;
    public bool ShowVictimAlliancePlain => VictimAlliance.Length > 0 && !HasVictimAllianceLink;
    public bool ShowFbPlain             => FbName.Length         > 0 && !HasFbLink;
    public bool ShowFbCorpPlain         => FbCorp.Length         > 0 && !HasFbCorpLink;
    public bool ShowFbAlliancePlain     => FbAlliance.Length     > 0 && !HasFbAllianceLink;

    public void OpenVictim()         => EntityNavigator.Instance.Entity(EntityKind.Pilot,      _victimCharId);
    public void OpenVictimCorp()     => EntityNavigator.Instance.Entity(EntityKind.PlayerCorp, _victimCorpId);
    public void OpenVictimAlliance() => EntityNavigator.Instance.Entity(EntityKind.Alliance,   _victimAllianceId);
    public void OpenFb()             => EntityNavigator.Instance.Entity(EntityKind.Pilot,      _fbCharId);
    public void OpenFbCorp()         => EntityNavigator.Instance.Entity(EntityKind.PlayerCorp, _fbCorpId);
    public void OpenFbAlliance()     => EntityNavigator.Instance.Entity(EntityKind.Alliance,   _fbAllianceId);

    /// <summary>The kill itself — the ship name, and double-click anywhere on the row.</summary>
    public void OpenKillmail() => EntityNavigator.Instance.Killmail(KillMailId);
    public void OpenShip()     => EntityNavigator.Instance.Item(_victimShipTypeId);

    /// <summary>Where it happened, on the map — the same destinations the Killmail tool uses.</summary>
    public bool HasSystemLink => _solarSystemId > 0 && SystemName.Length > 0;
    public bool HasRegionLink => _regionId      > 0 && RegionName.Length > 0;
    public bool ShowSystemPlain => SystemName.Length > 0 && !HasSystemLink;
    public bool ShowRegionPlain => RegionName.Length > 0 && !HasRegionLink;
    public void OpenSystem() => EntityNavigator.Instance.System(_solarSystemId);
    public void OpenRegion() => EntityNavigator.Instance.Region(_regionId);

    public int            KillMailId        { get; }
    public bool           IsLoss            { get; }
    public string         DateText          { get; }
    public string         TimeText          { get; }
    public string         ShipName          { get; }
    public string         SystemName        { get; }
    public string         ConstellationName { get; }
    public string         RegionName        { get; }
    public string         SecurityText      { get; }
    public string         SecurityColor     { get; }

    /// <summary>True security, on hover. The headline is the rounded band; this is the detail
    /// behind it — and the only place a null-sec system's real depth is visible.</summary>
    public string         SecurityTip       { get; }
    public string         VictimName        { get; }
    public string         VictimCorp        { get; }
    public string         VictimAlliance    { get; }
    public string         FbName            { get; }
    public string         FbCorp            { get; }
    public string         FbAlliance        { get; }
    public string         TotalIskText      { get; }

    // Red tint for rows that are the viewer's own loss. Bound by the Overview "Personal
    // Killmails" grid; the Corp Activity grid leaves it unbound, so its rows are unaffected.
    public IBrush RowTint => IsLoss
        ? new SolidColorBrush(Color.FromArgb(0x26, 0xcc, 0x44, 0x44))
        : Brushes.Transparent;

    private Bitmap? _shipRender;
    private Bitmap? _victimLogo;
    private Bitmap? _fbLogo;
    public Bitmap? ShipRender { get => _shipRender; private set => this.RaiseAndSetIfChanged(ref _shipRender, value); }
    public Bitmap? VictimLogo { get => _victimLogo; private set => this.RaiseAndSetIfChanged(ref _victimLogo, value); }
    public Bitmap? FbLogo     { get => _fbLogo;     private set => this.RaiseAndSetIfChanged(ref _fbLogo,     value); }

    public Activity24hKillRowVm(Activity24hKillRow r)
    {
        KillMailId        = r.KillMailId;
        IsLoss            = r.IsLoss;
        DateText          = r.Time.UtcDateTime.ToString("yyyy-MM-dd");
        TimeText          = r.Time.UtcDateTime.ToString("HH:mm");

        // The hull and the places in the interface language, and a corporation where it is an
        // NPC's — a rat's, or a pilot's starter corporation. Only for reading: every link on the
        // row goes by id. Pilots, their corporations and alliances stay as ESI names them.
        ShipName          = SdeNames.Type(r.VictimShipTypeId, r.ShipName);
        SystemName        = SdeNames.SolarSystem(r.SolarSystemId, r.SystemName);
        ConstellationName = SdeNames.Constellation(r.ConstellationId, r.ConstellationName);
        RegionName        = SdeNames.Region(r.RegionId, r.RegionName);
        VictimName        = r.VictimName;
        VictimCorp        = SdeNames.NpcCorporation(r.VictimCorpId, r.VictimCorp);
        VictimAlliance    = r.VictimAlliance;
        FbName            = r.FbName;
        FbCorp            = SdeNames.NpcCorporation(r.FbCorpId, r.FbCorp);
        FbAlliance        = r.FbAlliance;
        _victimShipTypeId = r.VictimShipTypeId;
        _solarSystemId    = r.SolarSystemId;
        _regionId         = r.RegionId;
        _victimCharId     = r.VictimCharId;
        _victimCorpId     = r.VictimCorpId;
        _victimAllianceId = r.VictimAllianceId;
        _fbCharId         = r.FbCharId;
        _fbCorpId         = r.FbCorpId;
        _fbAllianceId     = r.FbAllianceId;

        var sec       = r.SecurityStatus;
        SecurityText  = EveConsole.Services.SecurityLevel.Text(sec);
        SecurityColor = EveConsole.Services.SecurityLevel.Hex(sec);
        SecurityTip   = EveConsole.Services.SecurityLevel.Tip(sec);
        TotalIskText  = r.IskValue > 0 ? IskText.Short(r.IskValue) : "";
    }

    public Task LoadImagesAsync() => Task.WhenAll(
        _victimShipTypeId > 0
            ? LoadAsync($"https://images.evetech.net/types/{_victimShipTypeId}/render?size=64", v => ShipRender = v)
            : Task.CompletedTask,
        _victimAllianceId > 0
            ? LoadAsync($"https://images.evetech.net/alliances/{_victimAllianceId}/logo?size=32", v => VictimLogo = v)
            : _victimCorpId > 0
                ? LoadAsync($"https://images.evetech.net/corporations/{_victimCorpId}/logo?size=32", v => VictimLogo = v)
                : Task.CompletedTask,
        _fbAllianceId > 0
            ? LoadAsync($"https://images.evetech.net/alliances/{_fbAllianceId}/logo?size=32", v => FbLogo = v)
            : _fbCorpId > 0
                ? LoadAsync($"https://images.evetech.net/corporations/{_fbCorpId}/logo?size=32", v => FbLogo = v)
                : Task.CompletedTask
    );

    private static async Task LoadAsync(string url, Action<Bitmap?> set)
    {
        var bmp = await EveImageCache.GetAsync(url);
        OnUi.Post(() => set(bmp));
    }
}

// ── Main ViewModel ────────────────────────────────────────────────────────────

public class CorpActivityViewModel : ReactiveObject, IPeriodicRefresh, IDisposable
{
    /// <summary>Set the first time this tool is opened; until then its refresh timer is a
    /// no-op. See IPeriodicRefresh.</summary>
    public bool AutoRefreshEnabled { get; set; }

    private readonly CorpActivityService     _service;
    private readonly AppErrorLogger?     _errorLogger;
    private readonly CorpTop10ExcludeService _excludeSvc;
    private readonly CorpReportTitles         _titles;
    private CancellationTokenSource          _top10Cts = new();
    private int                              _refreshTick;

    // ── Corp selection ────────────────────────────────────────────────────────
    public ObservableCollection<Corporation> Corps { get; }

    private Corporation? _selectedCorp;
    public Corporation? SelectedCorp
    {
        get => _selectedCorp;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedCorp, value);
            // Remembered on this machine — a choice, not a pick made for the user while the list
            // fills, nor the null a refilled list passes through.
            _autoPicked = _picking;
            if (value is not null && !_picking) UiState.SetLong(UiState.CorpActivityCorp, value.Id);
        }
    }

    private bool _picking, _autoPicked;

    /// <summary>
    /// Selects the corporation chosen last time on this machine, else the first — when nothing is
    /// selected, or when the selection was this method's own and the remembered one has since
    /// been added. The corporations arrive one at a time at startup, and the first in is rarely
    /// the one that was chosen.
    /// </summary>
    private void PickRemembered()
    {
        if (Corps.Count == 0) return;
        var id   = UiState.GetLong(UiState.CorpActivityCorp, 0);
        var want = Corps.FirstOrDefault(c => c.Id == id);
        if (SelectedCorp is not null && Corps.Contains(SelectedCorp) && !(_autoPicked && want is not null)) return;

        _picking = true;
        try { SelectedCorp = want ?? Corps[0]; }
        finally { _picking = false; }
    }

    // ── Status ────────────────────────────────────────────────────────────────
    private string _status = CorpText.StatusSelectCorp;
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    private bool _isTop10Loading;
    public bool IsTop10Loading
    {
        get => _isTop10Loading;
        private set => this.RaiseAndSetIfChanged(ref _isTop10Loading, value);
    }

    // ── Wallet section ────────────────────────────────────────────────────────
    public ObservableCollection<CorpWalletMonthRowVm> WalletMonths { get; } = [];

    private bool _hasWalletData;
    public bool HasWalletData
    {
        get => _hasWalletData;
        private set => this.RaiseAndSetIfChanged(ref _hasWalletData, value);
    }

    // ── Daily chart ───────────────────────────────────────────────────────────
    public IReadOnlyList<ChartPeriodOption> ChartPeriods { get; } =
    [
        new(CorpText.PeriodLast30Days,  30),
        new(CorpText.PeriodLast60Days,  60),
        new(CorpText.PeriodLast90Days,  90),
        new(CorpText.PeriodLast6Months, 180),
        new(CorpText.PeriodLastYear,    365),
    ];

    private ChartPeriodOption _selectedChartPeriod;
    public ChartPeriodOption SelectedChartPeriod
    {
        get => _selectedChartPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedChartPeriod, value);
    }

    private ISeries[] _walletDailySeries = [];
    public ISeries[] WalletDailySeries
    {
        get => _walletDailySeries;
        private set => this.RaiseAndSetIfChanged(ref _walletDailySeries, value);
    }

    private Axis[] _walletDailyXAxes = [];
    public Axis[] WalletDailyXAxes
    {
        get => _walletDailyXAxes;
        private set => this.RaiseAndSetIfChanged(ref _walletDailyXAxes, value);
    }

    private Axis[] _walletDailyYAxes = [];
    public Axis[] WalletDailyYAxes
    {
        get => _walletDailyYAxes;
        private set => this.RaiseAndSetIfChanged(ref _walletDailyYAxes, value);
    }

    private ISeries[] _walletExpenseSeries = [];
    public ISeries[] WalletExpenseSeries
    {
        get => _walletExpenseSeries;
        private set => this.RaiseAndSetIfChanged(ref _walletExpenseSeries, value);
    }

    private Axis[] _walletExpenseXAxes = [];
    public Axis[] WalletExpenseXAxes
    {
        get => _walletExpenseXAxes;
        private set => this.RaiseAndSetIfChanged(ref _walletExpenseXAxes, value);
    }

    private Axis[] _walletExpenseYAxes = [];
    public Axis[] WalletExpenseYAxes
    {
        get => _walletExpenseYAxes;
        private set => this.RaiseAndSetIfChanged(ref _walletExpenseYAxes, value);
    }

    // ── Ratting / Industry tax tabs ───────────────────────────────────────────
    public IReadOnlyList<ChartPeriodOption> TaxPeriods { get; } =
    [
        new(CorpText.PeriodLast7Days,     7),
        new(CorpText.PeriodLast30Days,  30),
        new(CorpText.PeriodLast90Days,  90),
        new(CorpText.PeriodLast6Months, 180),
        new(CorpText.PeriodLastYear,    365),
    ];

    // Ratting
    private ChartPeriodOption _selectedRattingPeriod = null!;
    public ChartPeriodOption SelectedRattingPeriod
    {
        get => _selectedRattingPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedRattingPeriod, value);
    }

    public BulkObservableCollection<TaxPayerRowVm>      RattingTaxRows   { get; } = [];
    public BulkObservableCollection<WalletDetailRowVm>  RattingDetailRows { get; } = [];

    private ISeries[] _rattingDailySeries = [];
    public ISeries[] RattingDailySeries { get => _rattingDailySeries; private set => this.RaiseAndSetIfChanged(ref _rattingDailySeries, value); }
    private Axis[] _rattingDailyXAxes = [];
    public Axis[] RattingDailyXAxes    { get => _rattingDailyXAxes;  private set => this.RaiseAndSetIfChanged(ref _rattingDailyXAxes,  value); }
    private Axis[] _rattingDailyYAxes = [];
    public Axis[] RattingDailyYAxes    { get => _rattingDailyYAxes;  private set => this.RaiseAndSetIfChanged(ref _rattingDailyYAxes,  value); }

    // Donations
    private ChartPeriodOption _selectedDonationPeriod = null!;
    public ChartPeriodOption SelectedDonationPeriod
    {
        get => _selectedDonationPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedDonationPeriod, value);
    }

    public BulkObservableCollection<TaxPayerRowVm>      DonationRows       { get; } = [];
    public BulkObservableCollection<WalletDetailRowVm>  DonationDetailRows  { get; } = [];

    private ISeries[] _donationDailySeries = [];
    public ISeries[] DonationDailySeries { get => _donationDailySeries; private set => this.RaiseAndSetIfChanged(ref _donationDailySeries, value); }
    private Axis[] _donationDailyXAxes = [];
    public Axis[] DonationDailyXAxes    { get => _donationDailyXAxes;  private set => this.RaiseAndSetIfChanged(ref _donationDailyXAxes,  value); }
    private Axis[] _donationDailyYAxes = [];
    public Axis[] DonationDailyYAxes    { get => _donationDailyYAxes;  private set => this.RaiseAndSetIfChanged(ref _donationDailyYAxes,  value); }

    // Industry
    private ChartPeriodOption _selectedIndustryPeriod = null!;
    public ChartPeriodOption SelectedIndustryPeriod
    {
        get => _selectedIndustryPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedIndustryPeriod, value);
    }

    public BulkObservableCollection<TaxPayerRowVm>      IndustryTaxRows    { get; } = [];
    public BulkObservableCollection<WalletDetailRowVm>  IndustryDetailRows  { get; } = [];

    private ISeries[] _industryDailySeries = [];
    public ISeries[] IndustryDailySeries { get => _industryDailySeries; private set => this.RaiseAndSetIfChanged(ref _industryDailySeries, value); }
    private Axis[] _industryDailyXAxes = [];
    public Axis[] IndustryDailyXAxes    { get => _industryDailyXAxes;  private set => this.RaiseAndSetIfChanged(ref _industryDailyXAxes,  value); }
    private Axis[] _industryDailyYAxes = [];
    public Axis[] IndustryDailyYAxes    { get => _industryDailyYAxes;  private set => this.RaiseAndSetIfChanged(ref _industryDailyYAxes,  value); }

    // ── Killmail section ──────────────────────────────────────────────────────
    public ObservableCollection<CorpKillCharRowVm>     KillCharRows   { get; } = [];
    public BulkObservableCollection<Activity24hKillRowVm>  KillDetailRows { get; } = [];

    private ChartPeriodOption _selectedKillGridPeriod = null!;
    public ChartPeriodOption SelectedKillGridPeriod
    {
        get => _selectedKillGridPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedKillGridPeriod, value);
    }

    private IEnumerable<ISeries> _killDailySeries = [];
    public IEnumerable<ISeries> KillDailySeries { get => _killDailySeries; private set => this.RaiseAndSetIfChanged(ref _killDailySeries, value); }
    private Axis[] _killDailyXAxes = [];
    public Axis[] KillDailyXAxes   { get => _killDailyXAxes;  private set => this.RaiseAndSetIfChanged(ref _killDailyXAxes,  value); }
    private Axis[] _killDailyYAxes = [];
    public Axis[] KillDailyYAxes   { get => _killDailyYAxes;  private set => this.RaiseAndSetIfChanged(ref _killDailyYAxes,  value); }

    private bool _hasKillData;
    public bool HasKillData
    {
        get => _hasKillData;
        private set => this.RaiseAndSetIfChanged(ref _hasKillData, value);
    }

    // ── Monthly Activity section ──────────────────────────────────────────────
    public ObservableCollection<MonthlyActivityRowVm> MonthlyActivityRows { get; } = [];

    private IEnumerable<ISeries> _monthlyIskSeries = [];
    public IEnumerable<ISeries> MonthlyIskSeries { get => _monthlyIskSeries; private set => this.RaiseAndSetIfChanged(ref _monthlyIskSeries, value); }
    private IEnumerable<ISeries> _monthlyKillSeries = [];
    public IEnumerable<ISeries> MonthlyKillSeries { get => _monthlyKillSeries; private set => this.RaiseAndSetIfChanged(ref _monthlyKillSeries, value); }
    private IEnumerable<ISeries> _monthlyMineSeries = [];
    public IEnumerable<ISeries> MonthlyMineSeries { get => _monthlyMineSeries; private set => this.RaiseAndSetIfChanged(ref _monthlyMineSeries, value); }
    private IEnumerable<ISeries> _monthlyPlayerSeries = [];
    public IEnumerable<ISeries> MonthlyPlayerSeries { get => _monthlyPlayerSeries; private set => this.RaiseAndSetIfChanged(ref _monthlyPlayerSeries, value); }

    // ⚠️ One X axis EACH, though all three plot the same twelve months. An axis owns its paints,
    // and a Paint carries drawing state tied to the canvas it is used on — see ChartPaint.
    // Sharing one axis object across three CartesianChart controls would share those.
    private Axis[] _monthlyIskXAxes = [];
    public Axis[] MonthlyIskXAxes  { get => _monthlyIskXAxes;  private set => this.RaiseAndSetIfChanged(ref _monthlyIskXAxes,  value); }
    private Axis[] _monthlyKillXAxes = [];
    public Axis[] MonthlyKillXAxes { get => _monthlyKillXAxes; private set => this.RaiseAndSetIfChanged(ref _monthlyKillXAxes, value); }
    private Axis[] _monthlyMineXAxes = [];
    public Axis[] MonthlyMineXAxes { get => _monthlyMineXAxes; private set => this.RaiseAndSetIfChanged(ref _monthlyMineXAxes, value); }
    private Axis[] _monthlyIskYAxes = [];
    public Axis[] MonthlyIskYAxes   { get => _monthlyIskYAxes;  private set => this.RaiseAndSetIfChanged(ref _monthlyIskYAxes,  value); }
    private Axis[] _monthlyKillYAxes = [];
    public Axis[] MonthlyKillYAxes  { get => _monthlyKillYAxes; private set => this.RaiseAndSetIfChanged(ref _monthlyKillYAxes, value); }
    private Axis[] _monthlyMineYAxes = [];
    public Axis[] MonthlyMineYAxes  { get => _monthlyMineYAxes; private set => this.RaiseAndSetIfChanged(ref _monthlyMineYAxes, value); }
    private Axis[] _monthlyPlayerXAxes = [];
    public Axis[] MonthlyPlayerXAxes { get => _monthlyPlayerXAxes; private set => this.RaiseAndSetIfChanged(ref _monthlyPlayerXAxes, value); }
    private Axis[] _monthlyPlayerYAxes = [];
    public Axis[] MonthlyPlayerYAxes { get => _monthlyPlayerYAxes; private set => this.RaiseAndSetIfChanged(ref _monthlyPlayerYAxes, value); }

    private bool _hasMonthlyData;
    public bool HasMonthlyData
    {
        get => _hasMonthlyData;
        private set => this.RaiseAndSetIfChanged(ref _hasMonthlyData, value);
    }

    // ── Mining ledger ─────────────────────────────────────────────────────────
    public ObservableCollection<MiningLedgerRowVm>  MiningLedgerRows  { get; } = [];

    private readonly ReprocessingYields? _yields;
    private string _yieldsText = "";
    /// <summary>The yields the mined ore is valued at.</summary>
    public string YieldsText { get => _yieldsText; private set => this.RaiseAndSetIfChanged(ref _yieldsText, value); }

    public ObservableCollection<MiningLedgerRowVm>  MiningDetailRows  { get; } = [];

    private ChartPeriodOption _selectedMiningPeriod = null!;
    public ChartPeriodOption SelectedMiningPeriod
    {
        get => _selectedMiningPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedMiningPeriod, value);
    }

    private bool _hasMiningData;
    public bool HasMiningData
    {
        get => _hasMiningData;
        private set => this.RaiseAndSetIfChanged(ref _hasMiningData, value);
    }

    // ── Income / Expense by type ─────────────────────────────────────────────
    public ObservableCollection<WalletTypeRowVm>    IncomeTypeRows    { get; } = [];
    public ObservableCollection<WalletTypeRowVm>    ExpenseTypeRows   { get; } = [];
    public BulkObservableCollection<WalletDetailRowVm>  ExpenseDetailRows { get; } = [];
    public BulkObservableCollection<WalletDetailRowVm>  IncomeDetailRows  { get; } = [];

    // ── Detail filters ───────────────────────────────────────────────────────
    //
    // The type list is built from the rows actually present rather than from a fixed list of
    // ESI's ref types: thirty-seven exist, a given corp uses a handful, and offering the other
    // thirty as choices that return nothing is worse than not offering them.
    //
    // ⚠️ "All types" is a row in the list, not a null the user has to discover. A filter with
    // no way back to unfiltered is a trap.
    public BulkObservableCollection<RefTypeChoice> IncomeTypeChoices  { get; } = [];
    public BulkObservableCollection<RefTypeChoice> ExpenseTypeChoices { get; } = [];

    private RefTypeChoice? _selectedIncomeType;
    public RefTypeChoice? SelectedIncomeType
    {
        get => _selectedIncomeType;
        set { this.RaiseAndSetIfChanged(ref _selectedIncomeType, value); ReloadIncomeDetail(); }
    }

    private RefTypeChoice? _selectedExpenseType;
    public RefTypeChoice? SelectedExpenseType
    {
        get => _selectedExpenseType;
        set { this.RaiseAndSetIfChanged(ref _selectedExpenseType, value); ReloadExpenseDetail(); }
    }

    private string _incomeNameFilter = "";
    public string IncomeNameFilter
    {
        get => _incomeNameFilter;
        set { this.RaiseAndSetIfChanged(ref _incomeNameFilter, value); ReloadIncomeDetail(); }
    }

    private string _expenseNameFilter = "";
    public string ExpenseNameFilter
    {
        get => _expenseNameFilter;
        set { this.RaiseAndSetIfChanged(ref _expenseNameFilter, value); ReloadExpenseDetail(); }
    }

    private int _incomeDetailCount;
    public int IncomeDetailCount
    {
        get => _incomeDetailCount;
        private set => this.RaiseAndSetIfChanged(ref _incomeDetailCount, value);
    }

    private int _expenseDetailCount;
    public int ExpenseDetailCount
    {
        get => _expenseDetailCount;
        private set => this.RaiseAndSetIfChanged(ref _expenseDetailCount, value);
    }

    /// <summary>
    /// Reloads one detail grid after a filter changes.
    ///
    /// <para>⚠️ Started on the UI thread and NOT wrapped in Task.Run. The awaits inside resume
    /// on the captured context, which is what puts ResetTo back on the UI thread; running the
    /// whole thing on the pool mutates a bound collection from a background thread, and Avalonia
    /// throws. That threw silently into an empty catch, so choosing a type simply did
    /// nothing — no rows, no error, no clue.</para>
    ///
    /// <para>Not awaited, because a property setter that blocks on a query freezes the dropdown
    /// mid-selection. Failures land on the status line instead of being swallowed.</para>
    /// </summary>
    private void ReloadIncomeDetail() => ReloadDetail(LoadIncomeDetailAsync);
    private void ReloadExpenseDetail() => ReloadDetail(LoadExpenseDetailAsync);

    private void ReloadDetail(Func<long, CancellationToken, Task> load)
    {
        if (_isLoading || SelectedCorp is null) return;
        var corpId = SelectedCorp.Id;

        _ = LoadAsync();
        return;

        async Task LoadAsync()
        {
            try { await load(corpId, CancellationToken.None); }
            catch (Exception ex) { Status = string.Format(CorpText.StatusFilterFailed, ex.Message); }
        }
    }

    private ChartPeriodOption _selectedIncomePeriod = null!;
    public ChartPeriodOption SelectedIncomePeriod
    {
        get => _selectedIncomePeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedIncomePeriod, value);
    }

    private ChartPeriodOption _selectedExpensePeriod = null!;
    public ChartPeriodOption SelectedExpensePeriod
    {
        get => _selectedExpensePeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedExpensePeriod, value);
    }

    private IEnumerable<ISeries> _incomeSeries = [];
    public IEnumerable<ISeries> IncomeSeries { get => _incomeSeries; private set => this.RaiseAndSetIfChanged(ref _incomeSeries, value); }
    private IEnumerable<Axis> _incomeXAxes = [];
    public IEnumerable<Axis> IncomeXAxes   { get => _incomeXAxes;  private set => this.RaiseAndSetIfChanged(ref _incomeXAxes,  value); }
    private IEnumerable<Axis> _incomeYAxes = [];
    public IEnumerable<Axis> IncomeYAxes   { get => _incomeYAxes;  private set => this.RaiseAndSetIfChanged(ref _incomeYAxes,  value); }

    private IEnumerable<ISeries> _expenseSeries = [];
    public IEnumerable<ISeries> ExpenseSeries { get => _expenseSeries; private set => this.RaiseAndSetIfChanged(ref _expenseSeries, value); }
    private IEnumerable<Axis> _expenseXAxes = [];
    public IEnumerable<Axis> ExpenseXAxes   { get => _expenseXAxes;  private set => this.RaiseAndSetIfChanged(ref _expenseXAxes,  value); }
    private IEnumerable<Axis> _expenseYAxes = [];
    public IEnumerable<Axis> ExpenseYAxes   { get => _expenseYAxes;  private set => this.RaiseAndSetIfChanged(ref _expenseYAxes,  value); }

    // ── 24h Activity ─────────────────────────────────────────────────────────
    public ObservableCollection<Activity24hPlayerRowVm> Activity24hRatters  { get; } = [];
    public ObservableCollection<Activity24hPlayerRowVm> Activity24hIndustry { get; } = [];
    public ObservableCollection<Activity24hPlayerRowVm> Activity24hMiners   { get; } = [];
    public BulkObservableCollection<Activity24hKillRowVm>   Activity24hKills    { get; } = [];

    private string _activity24hPlayerCountText = "—";
    public string Activity24hPlayerCountText
    {
        get => _activity24hPlayerCountText;
        private set => this.RaiseAndSetIfChanged(ref _activity24hPlayerCountText, value);
    }

    private string _activity24hIncomeText = "—";
    public string Activity24hIncomeText
    {
        get => _activity24hIncomeText;
        private set => this.RaiseAndSetIfChanged(ref _activity24hIncomeText, value);
    }

    private string _activity24hExpenseText = "—";
    public string Activity24hExpenseText
    {
        get => _activity24hExpenseText;
        private set => this.RaiseAndSetIfChanged(ref _activity24hExpenseText, value);
    }

    public Action<int>? RequestOpenKillmail { get; set; }

    // ── Projects section ──────────────────────────────────────────────────────
    public ObservableCollection<CorpProjectRowVm> ActiveProjects  { get; } = [];
    public ObservableCollection<CorpProjectRowVm> HistoryProjects { get; } = [];

    private string _activeTotalRewardText  = "";
    private string _activeRemainingRewardText = "";
    public string ActiveTotalRewardText
    {
        get => _activeTotalRewardText;
        private set => this.RaiseAndSetIfChanged(ref _activeTotalRewardText, value);
    }
    public string ActiveRemainingRewardText
    {
        get => _activeRemainingRewardText;
        private set => this.RaiseAndSetIfChanged(ref _activeRemainingRewardText, value);
    }

    private bool _hasProjectData;
    public bool HasProjectData
    {
        get => _hasProjectData;
        private set => this.RaiseAndSetIfChanged(ref _hasProjectData, value);
    }

    // ── Project detail panel ──────────────────────────────────────────────────
    private CorpProjectRowVm? _selectedActiveProject;
    public CorpProjectRowVm? SelectedActiveProject
    {
        get => _selectedActiveProject;
        set => this.RaiseAndSetIfChanged(ref _selectedActiveProject, value);
    }

    private CorpProjectRowVm? _selectedHistoryProject;
    public CorpProjectRowVm? SelectedHistoryProject
    {
        get => _selectedHistoryProject;
        set => this.RaiseAndSetIfChanged(ref _selectedHistoryProject, value);
    }

    private CorpProjectRowVm? _selectedProject;
    public CorpProjectRowVm? SelectedProject
    {
        get => _selectedProject;
        private set => this.RaiseAndSetIfChanged(ref _selectedProject, value);
    }

    private bool _hasSelectedProject;
    public bool HasSelectedProject
    {
        get => _hasSelectedProject;
        private set => this.RaiseAndSetIfChanged(ref _hasSelectedProject, value);
    }

    public ObservableCollection<ProjectFieldVm>       ProjectInfoFields   { get; } = [];
    public ObservableCollection<ProjectFieldVm>       ProjectConfigFields { get; } = [];
    public ObservableCollection<ProjectContributorVm> ProjectContributors { get; } = [];

    private bool _hasProjectConfig;
    public bool HasProjectConfig
    {
        get => _hasProjectConfig;
        private set => this.RaiseAndSetIfChanged(ref _hasProjectConfig, value);
    }

    // ── Standing projects (MAINTAIN tab) ─────────────────────────────────────
    public ObservableCollection<StandingProjectRowVm> StandingProjectRows { get; } = [];
    public bool HasNoStandingProjects => StandingProjectRows.Count == 0;

    private bool _isLoadingMaintain;
    public bool IsLoadingMaintain
    {
        get => _isLoadingMaintain;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingMaintain, value);
    }

    private int _projectsInnerTabIndex;
    public int ProjectsInnerTabIndex
    {
        get => _projectsInnerTabIndex;
        set => this.RaiseAndSetIfChanged(ref _projectsInnerTabIndex, value);
    }

    // Index of the outer TabControl's "PROJECTS" tab — used to jump straight there from
    // an Overview alert (e.g. inactive standing projects).
    public const int ProjectsOuterTabIndex = 9;

    private int _selectedOuterTabIndex;
    public int SelectedOuterTabIndex
    {
        get => _selectedOuterTabIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedOuterTabIndex, value);
    }

    public void ShowStandingProjectsTab()
    {
        SelectedOuterTabIndex = ProjectsOuterTabIndex;
        ProjectsInnerTabIndex = 2;
    }

    public bool ShowProjectDetailPanel => _projectsInnerTabIndex != 2;

    public Func<CorpStandingProject?, Task<CorpStandingProject?>>? ShowStandingProjectDialog { get; set; }
    public Func<Task<bool>>? ConfirmDelete { get; set; }
    internal CorpActivityService Service => _service;

    public ReactiveCommand<Unit, Unit> AddStandingProjectCommand          { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> CloneStandingProjectCommand        { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> RefreshMaintainCommand             { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> OpenMaintainItemInBrowserCommand   { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddMaintainItemToBuyOrdersCommand  { get; private set; } = null!;

    public Action<int, string>? RequestOpenInItemBrowser { get; set; }
    /// <summary>Opens a new standing buy order on an item, the item filled in. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToStandingBuyOrders { get; set; }

    private StandingProjectRowVm? _selectedMaintainRow;
    public StandingProjectRowVm? SelectedMaintainRow
    {
        get => _selectedMaintainRow;
        set => this.RaiseAndSetIfChanged(ref _selectedMaintainRow, value);
    }

    // ── Top 10 lists ──────────────────────────────────────────────────────────
    public ObservableCollection<CorpTopPlayerRowVm> TopRatters      { get; } = [];
    public ObservableCollection<CorpTopPlayerRowVm> TopDonors       { get; } = [];
    public ObservableCollection<CorpTopPlayerRowVm> TopMiners       { get; } = [];
    public ObservableCollection<CorpTopPlayerRowVm> TopKillers      { get; } = [];
    public ObservableCollection<CorpTopPlayerRowVm> TopSoloKillers  { get; } = [];
    public ObservableCollection<CorpTopPlayerRowVm> TopContributors { get; } = [];
    public ObservableCollection<CorpTopPlayerRowVm> TopIndustry     { get; } = [];

    // ── Top 10 period selector ────────────────────────────────────────────────
    public IReadOnlyList<int>              Top10Years  { get; }
    public IReadOnlyList<Top10MonthOption> Top10Months { get; }

    private int _selectedTop10Year;
    public int SelectedTop10Year
    {
        get => _selectedTop10Year;
        set => this.RaiseAndSetIfChanged(ref _selectedTop10Year, value);
    }

    private Top10MonthOption? _selectedTop10Month;
    public Top10MonthOption? SelectedTop10Month
    {
        get => _selectedTop10Month;
        set => this.RaiseAndSetIfChanged(ref _selectedTop10Month, value);
    }

    // ── Monthly Summary ───────────────────────────────────────────────────────
    //
    // The grid and the clipboard export both render from this one collection, so the two
    // can never drift apart.
    public ObservableCollection<MonthSummaryLineVm> SummaryLines { get; } = [];

    public IReadOnlyList<int>              SummaryYears  { get; }
    public IReadOnlyList<Top10MonthOption> SummaryMonths { get; }

    private int _selectedSummaryYear;
    public int SelectedSummaryYear
    {
        get => _selectedSummaryYear;
        set => this.RaiseAndSetIfChanged(ref _selectedSummaryYear, value);
    }

    private Top10MonthOption? _selectedSummaryMonth;
    public Top10MonthOption? SelectedSummaryMonth
    {
        get => _selectedSummaryMonth;
        set => this.RaiseAndSetIfChanged(ref _selectedSummaryMonth, value);
    }

    private bool _isSummaryLoading;
    public bool IsSummaryLoading
    {
        get => _isSummaryLoading;
        private set => this.RaiseAndSetIfChanged(ref _isSummaryLoading, value);
    }

    private CancellationTokenSource? _summaryCts;

    /// <summary>Clipboard formats, shared with the sale poster so the two behave the same
    /// way. Affects only the exported text — the grids are unchanged.
    ///
    /// One selection backs both the Top 10 and the Monthly Summary dropdowns, and persists
    /// across sessions — see ExportFormatSettings.
    ///
    /// <para>⚠️ The format's name is what is saved and compared, in every language; only the
    /// label is looked up.</para></summary>
    public IReadOnlyList<Choice<string>> ExportFormats { get; } = OutputFormat.Choices;

    private string _selectedExportFormat = ExportFormatSettings.Default;
    public Choice<string> SelectedExportFormat
    {
        get => ExportFormats.FirstOrDefault(o => o.Value == _selectedExportFormat) ?? ExportFormats[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice, and must not be saved as one.
            if (value is null) { this.RaisePropertyChanged(); return; }
            _selectedExportFormat = value.Value;
            this.RaisePropertyChanged();
            if (_exportFormat is not null) _exportFormat.Format = _selectedExportFormat;
        }
    }

    // ── Commands ──────────────────────────────────────────────────────────────
    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    public CorpActivityViewModel(CorpActivityService service,
                                 ObservableCollection<Corporation> corps,
                                 CorpTop10ExcludeService? excludeSvc = null,
                                 CorpReportTitles? titles = null,
                                 SlackService? slack = null,
                                 ExportFormatSettings? exportFormat = null,
                                 AppErrorLogger? errorLogger = null,
                                 DiscordService? discord = null,
                                 ReprocessingYields? yields = null)
    {
        _yields       = yields;
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _service      = service;
        _excludeSvc   = excludeSvc!;
        _titles       = titles!;
        _slack        = slack;
        _discord      = discord;
        _exportFormat = exportFormat;

        // ⚠️ Added because this view model had none. Fifteen of its catch blocks traced to
        // Debug.WriteLine, which reaches nobody outside a debugger, so every failure on this
        // screen was invisible in the error log as well as on the screen itself.
        _errorLogger  = errorLogger;
        Corps         = corps;

        // Restored before any dropdown binds, so the saved choice is what the user sees.
        if (exportFormat is not null) _selectedExportFormat = exportFormat.Format;

        _selectedChartPeriod    = ChartPeriods[2];  // default 90 days
        _selectedRattingPeriod  = TaxPeriods[1];    // default 30 days
        _selectedDonationPeriod = TaxPeriods[1];    // default 30 days
        _selectedIndustryPeriod = TaxPeriods[1];    // default 30 days
        _selectedMiningPeriod   = TaxPeriods[1];    // default 30 days
        _selectedKillGridPeriod = TaxPeriods[1];    // default 30 days
        _selectedIncomePeriod   = TaxPeriods[1];    // default 30 days
        _selectedExpensePeriod  = TaxPeriods[1];    // default 30 days

        var now     = AppClock.UtcNow;
        Top10Years  = Enumerable.Range(now.Year - 2, 3).OrderByDescending(y => y).ToList();
        Top10Months = Enumerable.Range(1, 12)
            .Select(m => new Top10MonthOption(m, new DateTime(2000, m, 1).ToString("MMMM")))
            .ToList();
        _selectedTop10Year  = now.Year;
        _selectedTop10Month = Top10Months[now.Month - 1];

        // Same option lists as Top 10, but tracked separately so the two tabs can sit on
        // different months without fighting each other.
        SummaryYears          = Top10Years;
        SummaryMonths         = Top10Months;
        _selectedSummaryYear  = now.Year;
        _selectedSummaryMonth = Top10Months[now.Month - 1];

        // The corp chosen last time, if already available; again as the list populates (after
        // auth, or at startup one corp at a time).
        PickRemembered();
        System.Collections.Specialized.NotifyCollectionChangedEventHandler onCorps = (_, _) => PickRemembered();
        _life.Follow(() => Corps.CollectionChanged += onCorps, () => Corps.CollectionChanged -= onCorps);

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        RefreshCommand.ThrownExceptions.Subscribe(_ => { });

        AddStandingProjectCommand = ReactiveCommand.CreateFromTask(AddStandingProjectAsync);
        AddStandingProjectCommand.ThrownExceptions.Subscribe(_ => { });

        CloneStandingProjectCommand = ReactiveCommand.CreateFromTask(
            CloneStandingProjectAsync,
            this.WhenAnyValue(x => x.SelectedMaintainRow).Select(r => r is not null));
        CloneStandingProjectCommand.ThrownExceptions.Subscribe(_ => { });

        OpenMaintainItemInBrowserCommand = ReactiveCommand.Create(
            () => { if (SelectedMaintainRow is { IsDeliverItem: true, ItemTypeId: { } id })
                        RequestOpenInItemBrowser?.Invoke(id, SelectedMaintainRow.ItemTypeName); },
            this.WhenAnyValue(x => x.SelectedMaintainRow)
                .Select(r => r is { IsDeliverItem: true }));
        AddMaintainItemToBuyOrdersCommand = ReactiveCommand.Create(
            () => { if (SelectedMaintainRow is { IsDeliverItem: true, ItemTypeId: { } id })
                        AddToStandingBuyOrders?.Invoke([id]); },
            this.WhenAnyValue(x => x.SelectedMaintainRow)
                .Select(r => r is { IsDeliverItem: true }));
        OpenMaintainItemInBrowserCommand.ThrownExceptions.Subscribe(_ => { });

        RefreshMaintainCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (SelectedCorp is not null)
                await LoadStandingProjectsAsync((long)SelectedCorp.Id, CancellationToken.None);
        });
        RefreshMaintainCommand.ThrownExceptions.Subscribe(_ => { });

        this.WhenAnyValue(x => x.ProjectsInnerTabIndex)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(ShowProjectDetailPanel)));

        StandingProjectRows.CollectionChanged += (_, _)
            => this.RaisePropertyChanged(nameof(HasNoStandingProjects));

        this.WhenAnyValue(x => x.SelectedCorp)
            .Where(c => c is not null)
            .Subscribe(c => { _ = LoadAsync(CancellationToken.None); });

        this.WhenAnyValue(x => x.SelectedChartPeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null && !IsLoading)
            .Subscribe(p => { _ = LoadDailyChartAsync((long)SelectedCorp!.Id, CancellationToken.None); });

        this.WhenAnyValue(x => x.SelectedMiningPeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => _ = ReloadTabSafeAsync("mining", CorpText.StepMining, () => LoadMiningLedgerAsync((long)SelectedCorp!.Id, CancellationToken.None)));

        this.WhenAnyValue(x => x.SelectedRattingPeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => { _ = ReloadTabSafeAsync("ratting", CorpText.StepRatting, () => LoadRattingTabAsync((long)SelectedCorp!.Id, CancellationToken.None)); });

        this.WhenAnyValue(x => x.SelectedIndustryPeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => { _ = ReloadTabSafeAsync("industry", CorpText.StepIndustry, () => LoadIndustryTabAsync((long)SelectedCorp!.Id, CancellationToken.None)); });

        this.WhenAnyValue(x => x.SelectedDonationPeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => { _ = ReloadTabSafeAsync("donations", CorpText.StepDonations, () => LoadDonationTabAsync((long)SelectedCorp!.Id, CancellationToken.None)); });

        this.WhenAnyValue(x => x.SelectedKillGridPeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => _ = ReloadTabSafeAsync("kills", CorpText.StepKills, () => LoadKillsTabAsync((long)SelectedCorp!.Id, CancellationToken.None)));

        this.WhenAnyValue(x => x.SelectedIncomePeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => _ = ReloadTabSafeAsync("income", CorpText.StepIncome, () => LoadIncomeByTypeAsync((long)SelectedCorp!.Id, CancellationToken.None)));

        this.WhenAnyValue(x => x.SelectedExpensePeriod)
            .Skip(1)
            .Where(p => p is not null && SelectedCorp is not null)
            .Subscribe(p => _ = ReloadTabSafeAsync("expense", CorpText.StepExpense, () => LoadExpenseByTypeAsync((long)SelectedCorp!.Id, CancellationToken.None)));

        // Project selection — either grid drives the unified detail panel
        this.WhenAnyValue(x => x.SelectedActiveProject)
            .Where(p => p is not null)
            .Subscribe(p =>
            {
                _selectedHistoryProject = null;
                this.RaisePropertyChanged(nameof(SelectedHistoryProject));
                SelectedProject = p;
            });

        this.WhenAnyValue(x => x.SelectedHistoryProject)
            .Where(p => p is not null)
            .Subscribe(p =>
            {
                _selectedActiveProject = null;
                this.RaisePropertyChanged(nameof(SelectedActiveProject));
                SelectedProject = p;
            });

        this.WhenAnyValue(x => x.SelectedProject)
            .Subscribe(p =>
            {
                HasSelectedProject = p is not null;
                if (p is not null && SelectedCorp is not null)
                    _ = LoadProjectDetailAsync((long)SelectedCorp.Id, p, CancellationToken.None);
                else
                {
                    ProjectInfoFields.Clear();
                    ProjectConfigFields.Clear();
                    ProjectContributors.Clear();
                    HasProjectConfig = false;
                }
            });

        this.WhenAnyValue(x => x.SelectedTop10Year, x => x.SelectedTop10Month)
            .Skip(1)
            .Where(t => SelectedCorp is not null && t.Property2 is not null)
            .Subscribe(t =>
            {
                _top10Cts.Cancel();
                _top10Cts.Dispose();
                _top10Cts = new CancellationTokenSource();
                _ = SwitchTop10PeriodAsync((long)SelectedCorp!.Id, _top10Cts.Token);
            });

        this.WhenAnyValue(x => x.SelectedSummaryYear, x => x.SelectedSummaryMonth)
            .Skip(1)
            .Where(t => SelectedCorp is not null && t.Property2 is not null)
            .Subscribe(t =>
            {
                _summaryCts?.Cancel();
                _summaryCts?.Dispose();
                _summaryCts = new CancellationTokenSource();
                _ = LoadMonthlySummaryAsync((long)SelectedCorp!.Id, _summaryCts.Token);
            });

        // Light refresh every 60 s; full refresh (including detail tabs) every 5 min (tick 5).
        // ⚠️ Gated and labelled — see InvLevelViewModel for why.
        _life.Keep(Observable.Interval(TimeSpan.FromSeconds(60))
            .Where(_ => AutoRefreshEnabled)
            .ObserveOnUi("CorpActivity.AutoRefresh")
            .Where(_ => SelectedCorp is not null && !IsLoading)
            .Subscribe(_ =>
            {
                _refreshTick++;
                var t = _refreshTick % 5 == 0 ? LoadAsync(CancellationToken.None) : LoadLightAsync(CancellationToken.None);
            }));
    }

    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task LoadAsync(CancellationToken ct = default)
    {
        if (IsLoading || SelectedCorp is null) return;
        IsLoading = true;
        _stepFailures.Clear();
        var corpId     = (long)SelectedCorp.Id;
        var excludeIds = _excludeSvc.GetExcludeIds();
        try
        {
            // The kill, mining, wallet and project rows word SDE names in the interface language,
            // so the names are awaited once, before the first of them is built. The later
            // refreshes find them loaded.
            await SdeNames.EnsureLoadedAsync(ct);

            await RunStep("wallet",           CorpText.StepWallet,          () => LoadWalletAsync(corpId, ct));
            await RunStep("daily chart",      CorpText.StepDailyChart,      () => LoadDailyChartAsync(corpId, ct));
            await RunStep("kills",            CorpText.StepKills,           () => LoadKillsTabAsync(corpId, ct));
            await RunStep("monthly activity", CorpText.StepMonthlyActivity, () => LoadMonthlyActivityAsync(corpId, ct));
            await RunStep("projects",         CorpText.StepProjects,        () => LoadProjectsAsync(corpId, ct));

            var (since, until) = GetTop10DateRange();
            await RunStep("top 10",          CorpText.StepTop10,          () => LoadAllTop10Async(corpId, excludeIds, since, until, ct));
            await RunStep("monthly summary", CorpText.StepMonthlySummary, () => LoadMonthlySummaryAsync(corpId, ct));
            await RunStep("mining",          CorpText.StepMining,         () => LoadMiningLedgerAsync(corpId, ct));
            await RunStep("ratting",         CorpText.StepRatting,        () => LoadRattingTabAsync(corpId, ct));
            await RunStep("donations",       CorpText.StepDonations,      () => LoadDonationTabAsync(corpId, ct));
            await RunStep("industry",        CorpText.StepIndustry,       () => LoadIndustryTabAsync(corpId, ct));
            await RunStep("income by type",  CorpText.StepIncomeByType,   () => LoadIncomeByTypeAsync(corpId, ct));
            await RunStep("expense by type", CorpText.StepExpenseByType,  () => LoadExpenseByTypeAsync(corpId, ct));
            await RunStep("24h activity",    CorpText.Step24hActivity,    () => Load24hActivityAsync(corpId, ct));

            Status = LoadedStatus(SelectedCorp.Name);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // Light refresh for the 60s timer — skips detail journal rows in each tab.
    private async Task LoadLightAsync(CancellationToken ct = default)
    {
        if (IsLoading || SelectedCorp is null) return;
        IsLoading = true;
        _stepFailures.Clear();
        var corpId     = (long)SelectedCorp.Id;
        var excludeIds = _excludeSvc.GetExcludeIds();
        try
        {
            await RunStep("wallet",           CorpText.StepWallet,          () => LoadWalletAsync(corpId, ct));
            await RunStep("daily chart",      CorpText.StepDailyChart,      () => LoadDailyChartAsync(corpId, ct));
            await RunStep("kills",            CorpText.StepKills,           () => LoadKillsTabAsync(corpId, ct));
            await RunStep("monthly activity", CorpText.StepMonthlyActivity, () => LoadMonthlyActivityAsync(corpId, ct));
            await RunStep("projects",         CorpText.StepProjects,        () => LoadProjectsAsync(corpId, ct));

            var (since, until) = GetTop10DateRange();
            await RunStep("top 10",       CorpText.StepTop10,       () => LoadAllTop10Async(corpId, excludeIds, since, until, ct));
            await RunStep("mining",       CorpText.StepMining,      () => LoadMiningLedgerAsync(corpId, ct));
            await RunStep("24h activity", CorpText.Step24hActivity, () => Load24hActivityAsync(corpId, ct));

            Status = LoadedStatus(SelectedCorp.Name);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Which steps failed during the current load.
    ///
    /// <para>⚠️ Collected rather than only announced. Each step set Status on its way past, and
    /// the line after the last step set it to "Loaded — &lt;corp&gt;" unconditionally, so a failed
    /// tab ended up with an empty grid beneath a status line saying everything had loaded. That
    /// is what made a broken mining query read as a configuration problem.</para>
    /// </summary>
    private readonly List<string> _stepFailures = [];

    /// <summary>
    /// A sub-step that failed inside a step, recorded so the closing status still knows.
    ///
    /// <para>⚠️ The tabs that load several lists — Top 10, the 24-hour summary — catch around
    /// each one so a single failure does not take the others with it. Sound, except that
    /// swallowing it also hides it from RunStep, which then sees the step succeed and lets the
    /// status say "Loaded" above an empty list. Logging alone was not enough: it put the reason
    /// somewhere, and left the screen claiming everything was fine.</para>
    /// </summary>
    /// <remarks>⚠️ Two names for every step: <paramref name="what"/> is the English one the error
    /// log files it under, <paramref name="label"/> the words the status line shows.</remarks>
    private void StepFailed(string what, string label, Exception ex)
    {
        _errorLogger?.Log("CorpActivityViewModel", what, ex);
        _stepFailures.Add(label);
    }

    /// <remarks>⚠️ <paramref name="name"/> goes to the error log and stays English;
    /// <paramref name="label"/> is what the status line shows.</remarks>
    private async Task RunStep(string name, string label, Func<Task> step)
    {
        try
        {
            Status = string.Format(CorpText.StatusLoadingStep, label);
            await step();
        }
        catch (Exception ex)
        {
            _errorLogger?.Log("CorpActivityViewModel", $"{name} step", ex);
            _stepFailures.Add(label);
            Status = string.Format(CorpText.StatusStepFailed, label, ex.Message);
        }
    }

    /// <summary>The closing status, which has to survive the steps that went wrong.</summary>
    private string LoadedStatus(string corpName) =>
        _stepFailures.Count == 0
            ? string.Format(CorpText.StatusLoaded, corpName)
            : string.Format(CorpText.StatusLoadedWithFailures, corpName, string.Join(CommonText.ListSeparator, _stepFailures));

    /// <remarks><paramref name="name"/> for the error log, <paramref name="label"/> for the status
    /// line — see RunStep.</remarks>
    private async Task ReloadTabSafeAsync(string name, string label, Func<Task> load)
    {
        try
        {
            Status = string.Format(CorpText.StatusRefreshingStep, label);
            await load();
            Status = SelectedCorp is not null ? string.Format(CorpText.StatusLoaded, SelectedCorp.Name) : CorpText.StatusReady;
        }
        catch (Exception ex)
        {
            _errorLogger?.Log("CorpActivityViewModel", $"period reload {name}", ex);
            Status = string.Format(CorpText.StatusStepReloadFailed, label, ex.Message);
        }
    }

    private async Task LoadWalletAsync(long corpId, CancellationToken ct)
    {
        var months = await _service.GetWalletMonthsAsync(corpId, 12, ct);
        WalletMonths.Clear();
        foreach (var m in months) WalletMonths.Add(new CorpWalletMonthRowVm(m));
        HasWalletData = WalletMonths.Count > 0;
    }

    private async Task LoadDailyChartAsync(long corpId, CancellationToken ct = default)
    {
        var incRows = await _service.GetDailyWalletAsync(corpId, SelectedChartPeriod.Days, ct);
        var expRows = await _service.GetDailyExpenseWalletAsync(corpId, SelectedChartPeriod.Days, ct);
        BuildDailyChart(incRows);
        BuildExpenseChart(expRows);
    }

    private static (Axis[] xAxes, Axis[] yAxes) BuildChartAxes(int rowCount)
    {
        bool moreThan60 = rowCount > 60;
        return
        (
            [
                new DateTimeAxis(TimeSpan.FromDays(1),
                    d => d.ToString(moreThan60 ? CommonText.DateMonthYearShort : "MM/dd"))
                {
                    TextSize        = FontSizes.Small,
                    LabelsPaint     = ChartPaint.Labels,
                    SeparatorsPaint = ChartPaint.Separators,
                },
            ],
            [
                new Axis
                {
                    TextSize        = FontSizes.Small,
                    LabelsPaint     = ChartPaint.Labels,
                    SeparatorsPaint = ChartPaint.Separators,
                    Labeler         = v => IskText.Axis(v),
                },
            ]
        );
    }

    private void BuildDailyChart(List<WalletDayRow> rows)
    {
        if (rows.Count == 0) { WalletDailySeries = []; WalletDailyXAxes = []; WalletDailyYAxes = []; return; }
        var totals = rows.Select(r => new DailyAmountRow(r.Day,
            r.RattingTax + r.MiningTax + r.Donations + r.IndustryTax +
            r.ContractIncome + r.MarketIncome + r.OtherIncome)).ToList();
        (WalletDailySeries, WalletDailyXAxes, WalletDailyYAxes) =
            BuildTaxChart(totals, new SKColor(106, 170, 136));
    }

    private void BuildExpenseChart(List<WalletExpenseDayRow> rows)
    {
        if (rows.Count == 0) { WalletExpenseSeries = []; WalletExpenseXAxes = []; WalletExpenseYAxes = []; return; }
        var totals = rows.Select(r => new DailyAmountRow(r.Day,
            r.MarketExpense + r.ContractExpense + r.AccountWithdraw + r.ProjectPayouts + r.OtherExpense)).ToList();
        (WalletExpenseSeries, WalletExpenseXAxes, WalletExpenseYAxes) =
            BuildTaxChart(totals, new SKColor(204, 119, 102));
    }

    private (DateTimeOffset Since, DateTimeOffset Until) GetTop10DateRange()
    {
        var month = SelectedTop10Month ?? Top10Months[AppClock.UtcNow.Month - 1];
        var since = new DateTimeOffset(SelectedTop10Year, month.Number, 1, 0, 0, 0, TimeSpan.Zero);
        return (since, since.AddMonths(1));
    }

    private void ClearTop10Lists()
    {
        TopRatters.Clear();
        TopIndustry.Clear();
        TopKillers.Clear();
        TopSoloKillers.Clear();
        TopMiners.Clear();
        TopContributors.Clear();
    }

    // ── Slack ────────────────────────────────────────────────────────────────
    // The post button only shows once a token and a Top 10 channel are configured. Re-checked when
    // the Settings window closes (see MainWindow.OpenSettingsAsync).

    private readonly SlackService? _slack;
    private readonly ExportFormatSettings? _exportFormat;

    public bool IsSlackTop10Configured => _slack?.IsConfigured(SlackService.AreaCorpTop10) == true;

    /// <summary>Where a post would land, for the button's tooltip. A webhook carries its own
    /// destination and exposes no channel name, so it says so rather than showing nothing.</summary>
    public string SlackTop10ChannelText =>
        _slack?.UsesWebhook(SlackService.AreaCorpTop10) == true
            ? CorpText.SlackViaWebhook
            : _slack?.ChannelName(SlackService.AreaCorpTop10) is { Length: > 0 } n ? $"#{n}" : "";

    private string _slackStatus = "";
    public string SlackStatus { get => _slackStatus; private set => this.RaiseAndSetIfChanged(ref _slackStatus, value); }

    public bool IsSlackMonthlyConfigured => _slack?.IsConfigured(SlackService.AreaCorpMonthly) == true;

    public string SlackMonthlyChannelText =>
        _slack?.UsesWebhook(SlackService.AreaCorpMonthly) == true
            ? CorpText.SlackViaWebhook
            : _slack?.ChannelName(SlackService.AreaCorpMonthly) is { Length: > 0 } m ? $"#{m}" : "";

    /// <summary>Where a post went, as the status line names it: "#channel", or Slack itself
    /// when a webhook (which names no channel) or an unknown channel took it. Not the tooltip's
    /// "via webhook", which does not fit "Posted to …".</summary>
    private string SlackDestination(string area) =>
        _slack?.UsesWebhook(area) == true ? CorpText.SlackDestinationWebhook
        : _slack?.ChannelName(area) is { Length: > 0 } n ? $"#{n}"
        : CorpText.SlackDestinationSlack;

    public void RefreshSlackState()
    {
        this.RaisePropertyChanged(nameof(IsSlackTop10Configured));
        this.RaisePropertyChanged(nameof(SlackTop10ChannelText));
        this.RaisePropertyChanged(nameof(IsSlackMonthlyConfigured));
        this.RaisePropertyChanged(nameof(SlackMonthlyChannelText));
    }

    // The Top 10 is a low-volume, deliberate post. Re-posting inside this window asks for
    // confirmation first, so a stray double-click doesn't spam the channel.
    private static readonly TimeSpan SlackRepostWindow = TimeSpan.FromHours(24);

    /// <summary>Asked before re-posting within the cooldown; return true to post anyway.</summary>
    public Func<string, Task<bool>>? ConfirmSlackRepost { get; set; }

    /// <summary>Posts the Top 10 export to the configured channel, as the capsuleer.</summary>
    public async Task PostTop10ToSlackAsync(bool includeIsk)
    {
        if (_slack is null) return;
        var channel = _slack.ChannelId(SlackService.AreaCorpTop10);
        var viaHook = _slack.UsesWebhook(SlackService.AreaCorpTop10);
        if (string.IsNullOrEmpty(channel) && !viaHook) { SlackStatus = CorpText.SlackNoDestination; return; }

        // Guard against accidental double-posting.
        if (_slack.LastPostAt(SlackService.AreaCorpTop10) is { } last
            && AppClock.UtcNow - last < SlackRepostWindow
            && ConfirmSlackRepost is not null)
        {
            var confirmed = await ConfirmSlackRepost(
                string.Format(CorpText.Top10AlreadyPosted, NotificationSummary.Age(last)) + "\n\n" +
                CorpText.PostItAgain);
            if (!confirmed) { SlackStatus = CorpText.SlackPostCancelled; return; }
        }

        SlackStatus = CorpText.SlackPosting;
        // Plain Text is wrapped in a code block so the padded columns line up in Slack's
        // proportional font; a markup format is posted raw, since a code block would show
        // its bold markers literally instead of rendering them.
        var plain = _selectedExportFormat == "Plain Text";
        var body  = BuildTop10Export(includeIsk);
        var sent  = await SlackMessageSplitter.PostAsync(plain ? $"```\n{body}\n```" : body,
            (part, ct) => _slack.PostAreaAsync(SlackService.AreaCorpTop10, part, ct: ct), CancellationToken.None);
        if (sent.Posted > 0) await _slack.SetLastPostAsync(SlackService.AreaCorpTop10, AppClock.UtcNow);
        SlackStatus = SlackPostStatus(sent, SlackDestination(SlackService.AreaCorpTop10));
    }

    /// <summary>
    /// The status line for a listing posted in parts.
    ///
    /// <para>⚠️ Posted through <see cref="SlackMessageSplitter"/>, never whole: a listing longer
    /// than Slack's limit is split by Slack wherever the length runs out, through the middle of a
    /// table, and ties at the foot of a Top 10 mean no list has a fixed length.</para>
    /// </summary>
    private static string SlackPostStatus(SlackPartsResult sent, string where) =>
        sent.AllPosted
            ? sent.Total > 1
                ? Plurals.Format(CorpText.ResourceManager, nameof(CorpText.SlackPostedInPartsOther),
                                 sent.Total, where, AppClock.Now)
                : string.Format(CorpText.SlackPosted, where, AppClock.Now)
        : sent.Posted == 0
            ? string.Format(CorpText.SlackPostFailed, sent.Error)
            : string.Format(CorpText.SlackPostedPartly, sent.Posted, sent.Total, where, sent.Error);

    /// <summary>
    /// Posts the monthly summary to its own configured channel.
    ///
    /// Plain Text goes inside a code block so the padded columns survive Slack's
    /// proportional font. Any other format is posted as-is: its whole point is markup, and
    /// a code block would show the bold markers literally instead of rendering them.
    /// </summary>
    public async Task PostMonthlySummaryToSlackAsync()
    {
        if (_slack is null) return;
        var channel = _slack.ChannelId(SlackService.AreaCorpMonthly);
        var viaHook = _slack.UsesWebhook(SlackService.AreaCorpMonthly);
        if (string.IsNullOrEmpty(channel) && !viaHook) { SlackStatus = CorpText.SlackNoDestination; return; }

        if (_slack.LastPostAt(SlackService.AreaCorpMonthly) is { } last
            && AppClock.UtcNow - last < SlackRepostWindow
            && ConfirmSlackRepost is not null)
        {
            var confirmed = await ConfirmSlackRepost(
                string.Format(CorpText.SummaryAlreadyPosted, NotificationSummary.Age(last)) + "\n\n" +
                CorpText.PostItAgain);
            if (!confirmed) { SlackStatus = CorpText.SlackPostCancelled; return; }
        }

        SlackStatus = CorpText.SlackPosting;
        var plain = _selectedExportFormat == "Plain Text";
        var body  = BuildMonthlySummaryExport();
        var sent  = await SlackMessageSplitter.PostAsync(plain ? $"```\n{body}\n```" : body,
            (part, ct) => _slack.PostAreaAsync(SlackService.AreaCorpMonthly, part, ct: ct), CancellationToken.None);
        if (sent.Posted > 0) await _slack.SetLastPostAsync(SlackService.AreaCorpMonthly, AppClock.UtcNow);
        SlackStatus = SlackPostStatus(sent, SlackDestination(SlackService.AreaCorpMonthly));
    }

    // ── Discord ──────────────────────────────────────────────────────────────
    // A button of its own beside Slack's, shown only once a Discord webhook is set for the area:
    // most people use one or the other, and whoever set both sees both. Re-checked when the
    // Settings window closes (see MainWindow.OpenSettingsAsync).
    //
    // ⚠️ Discord's own status line and repost guard. A Slack post of the Top 10 says nothing about
    // whether Discord has it, and one status line would have each post overwrite the other's result.

    private readonly DiscordService? _discord;

    public bool IsDiscordTop10Configured   => _discord?.IsConfigured(DiscordService.AreaCorpTop10)   == true;
    public bool IsDiscordMonthlyConfigured => _discord?.IsConfigured(DiscordService.AreaCorpMonthly) == true;

    /// <summary>The webhook a post would go to, by the name it was given, for the button's tooltip.</summary>
    public string DiscordTop10HookText   => _discord?.WebhookName(DiscordService.AreaCorpTop10)   ?? "";
    public string DiscordMonthlyHookText => _discord?.WebhookName(DiscordService.AreaCorpMonthly) ?? "";

    private string _discordStatus = "";
    public string DiscordStatus { get => _discordStatus; private set => this.RaiseAndSetIfChanged(ref _discordStatus, value); }

    public void RefreshDiscordState()
    {
        this.RaisePropertyChanged(nameof(IsDiscordTop10Configured));
        this.RaisePropertyChanged(nameof(IsDiscordMonthlyConfigured));
        this.RaisePropertyChanged(nameof(DiscordTop10HookText));
        this.RaisePropertyChanged(nameof(DiscordMonthlyHookText));
    }

    /// <summary>
    /// Posts the Top 10 to the area's Discord webhook, without ISK like the Slack button.
    ///
    /// <para>⚠️ Always in the Discord format, whatever the clipboard format is set to: what arrives
    /// is exactly what "copy as Discord" gives. Slack's button posts the selected format because
    /// Slack's markup and the clipboard's were once the same choice; Discord has one right answer.</para>
    /// </summary>
    public Task PostTop10ToDiscordAsync(bool includeIsk) =>
        PostToDiscordAsync(DiscordService.AreaCorpTop10,
            () => BuildTop10Export("Discord", includeIsk), CorpText.Top10AlreadyPostedDiscord);

    /// <summary>Posts the monthly summary to its Discord webhook, in the Discord format.</summary>
    public Task PostMonthlySummaryToDiscordAsync() =>
        PostToDiscordAsync(DiscordService.AreaCorpMonthly,
            () => BuildMonthlySummaryExport("Discord"), CorpText.SummaryAlreadyPostedDiscord);

    private async Task PostToDiscordAsync(string area, Func<string> build, string alreadyPosted)
    {
        if (_discord is null) return;
        if (!_discord.IsConfigured(area)) { DiscordStatus = CorpText.DiscordNoDestination; return; }

        // The same guard as Slack's, against a stray double-click posting twice.
        if (_discord.LastPostAt(area) is { } last
            && AppClock.UtcNow - last < SlackRepostWindow
            && ConfirmSlackRepost is not null)
        {
            var confirmed = await ConfirmSlackRepost(
                string.Format(alreadyPosted, NotificationSummary.Age(last)) + "\n\n" + CorpText.PostItAgain);
            if (!confirmed) { DiscordStatus = CorpText.SlackPostCancelled; return; }
        }

        DiscordStatus = CorpText.DiscordPosting;
        var sent = await _discord.PostAreaAsync(area, build(), CancellationToken.None);
        if (sent.Posted > 0) await _discord.SetLastPostAsync(area, AppClock.UtcNow);

        var where = _discord.WebhookName(area);
        DiscordStatus = sent.AllPosted
            ? sent.Total > 1
                ? Plurals.Format(CorpText.ResourceManager, nameof(CorpText.SlackPostedInPartsOther),
                                 sent.Total, where, AppClock.Now)
                : string.Format(CorpText.SlackPosted, where, AppClock.Now)
            : sent.Posted == 0
                ? string.Format(CorpText.DiscordPostFailed, sent.Error)
                : string.Format(CorpText.DiscordPostedPartly, sent.Posted, sent.Total, where, sent.Error);
    }

    // ── Monthly Summary ───────────────────────────────────────────────────────

    private async Task LoadMonthlySummaryAsync(long corpId, CancellationToken ct = default)
    {
        var year  = SelectedSummaryYear;
        var month = SelectedSummaryMonth?.Number ?? AppClock.UtcNow.Month;

        IsSummaryLoading = true;
        try
        {
            var s = await _service.GetMonthSummaryAsync(corpId, year, month, ct);
            ct.ThrowIfCancellationRequested();
            BuildSummaryLines(s);
        }
        catch (OperationCanceledException) { /* month switched again — discard */ }
        catch (Exception ex)
        {
            _errorLogger?.Log("CorpActivityViewModel", "Monthly summary", ex);
            SummaryLines.Clear();
        }
        finally { IsSummaryLoading = false; }
    }

    /// <summary>
    /// Maps the report's lines into grid rows.
    ///
    /// <para>⚠️ What the summary SAYS lives in MonthlySummaryReport, not here. A scheduled
    /// post has no screen to read this from, and a second copy of these lines that drifted
    /// from the grid would be the thing everybody asked about.</para>
    /// </summary>
    private void BuildSummaryLines(CorpActivityService.MonthSummary s)
    {
        SummaryLines.Clear();
        foreach (var l in MonthlySummaryReport.Build(s, _titles))
            SummaryLines.Add(new MonthSummaryLineVm
            {
                Label      = l.Label,
                Value      = l.Value,
                Change     = l.Change,
                Percent    = l.Percent,
                IsHeader   = l.IsHeader,
                IsTotal    = l.IsTotal,
                ValueColor = l.ValueColor,
            });
    }

    /// <summary>Month-over-month movement as a percentage. Blank when the previous month
    /// was zero — a percentage change from nothing is undefined, not infinite.</summary>
    // ── Column layout for exported text ───────────────────────────────────────
    //
    // Columns are space-padded and the data rows are wrapped in the target platform's
    // code-block syntax, which switches it to a monospace font where padding is exact.
    //
    // Tabs were tried first and cannot work: Slack renders messages proportionally and its
    // tab stops are pixel-based, so which stop a row reaches depends on the pixel width of
    // the text before it, and no count of characters predicts that. Adjusting the tab count
    // per platform only moves the misalignment. Fencing is also the only approach that
    // works for Copy to Clipboard, which is how most people post — the Block Kit rich_text
    // route would only have helped the API-based Post to Slack button.
    //
    // Headers stay OUTSIDE the fence so they can still be bold; only the rows go inside.

    private static (string Open, string Close) CodeFence(string formatName) => formatName switch
    {
        "Slack" or "Discord" or "Markdown" => ("```", "```"),
        "HTML"                             => ("<pre>", "</pre>"),
        "BBCode"                           => ("[code]", "[/code]"),
        _                                  => ("", ""),   // Plain Text needs no fence
    };

    private static int[] ColumnWidths(IReadOnlyList<string[]> rows, int columns)
    {
        var widths = new int[columns];
        for (var i = 0; i < columns; i++)
            widths[i] = rows.Count == 0 ? 0 : rows.Max(r => MonoColumns.Width(r[i]));
        return widths;
    }

    /// <summary>Space-padded row. Two spaces of gutter between columns; the last populated
    /// cell is not padded, so there is no trailing whitespace.</summary>
    private static string PaddedRow(string[] cells, int[] widths)
    {
        var last = cells.Length - 1;
        while (last > 0 && string.IsNullOrEmpty(cells[last])) last--;

        var sb = new System.Text.StringBuilder();
        for (var i = 0; i <= last; i++)
            sb.Append(i == last ? cells[i] : MonoColumns.PadRight(cells[i], widths[i] + 2));
        return sb.ToString();
    }

    /// <summary>
    /// The summary as text for Slack / Discord / forums, in the currently selected format.
    /// Walks the same lines the grid shows, so the two cannot disagree.
    ///
    /// The rule lines under the title and each section are kept in every format — they
    /// carry the structure when a client renders markup weakly or not at all, and bold is
    /// an addition to them rather than a replacement.
    /// </summary>
    public string BuildMonthlySummaryExport() => BuildMonthlySummaryExport(_selectedExportFormat);

    public string BuildMonthlySummaryExport(string formatName) =>
        MonthlySummaryReport.Export(
            [.. SummaryLines.Select(l => new MonthlySummaryReport.SummaryLine(
                l.Label, l.Value, l.Change, l.Percent, l.IsHeader, l.ValueColor, l.IsTotal))],
            MonthlySummaryReport.Header(SelectedCorp?.Name,
                                       SelectedSummaryMonth?.Name ?? "?",
                                       SelectedSummaryYear,
                                       _titles.HeaderPrefix),
            formatName);

    // includeIsk true → "rank  name\tamount"; false → "rank  name\t%" (name + share only).
    public string BuildTop10Export() => BuildTop10Export(includeIsk: true);
    public string BuildTop10ExportNoIsk() => BuildTop10Export(includeIsk: false);

    private string BuildTop10Export(bool includeIsk) => BuildTop10Export(_selectedExportFormat, includeIsk);

    /// <summary>The Top 10 export in a named format — Discord's posts ask for "Discord" whatever the
    /// clipboard format is set to, so they post what copying as Discord would give.</summary>
    private string BuildTop10Export(string formatName, bool includeIsk)
    {
        var fmt   = OutputFormat.ByName(formatName);
        var plain = fmt.Name == "Plain Text";

        var month = SelectedTop10Month?.Name ?? "?";
        var year  = SelectedTop10Year;
        var corp  = SelectedCorp?.Name;
        var header = string.IsNullOrWhiteSpace(corp)
            ? string.Format(CorpText.Top10ExportHeader, month, year)
            : string.Format(CorpText.Top10ExportHeaderCorp, corp, month, year);

        var sb = new System.Text.StringBuilder();

        // alwaysAmount forces the count column even in the no-ISK export — Kills has no ISK value,
        // so its "amount" is the kill count and there is nothing meaningful to show as a percentage.
        string[] Cells(CorpTopPlayerRowVm r, bool alwaysAmount) =>
            [$"{r.Rank}.", r.CharacterName, includeIsk || alwaysAmount ? r.AmountText : r.PercentText];

        // One grid across every list, so the five sections line up with each other rather
        // than each finding its own column widths.
        var allRows = new List<string[]>();
        allRows.AddRange(TopRatters.Select(r => Cells(r, false)));
        allRows.AddRange(TopMiners.Select(r => Cells(r, false)));
        allRows.AddRange(TopKillers.Select(r => Cells(r, true)));
        allRows.AddRange(TopSoloKillers.Select(r => Cells(r, true)));
        allRows.AddRange(TopContributors.Select(r => Cells(r, false)));
        allRows.AddRange(TopIndustry.Select(r => Cells(r, false)));
        var widths = ColumnWidths(allRows, 3);
        var (open, close) = CodeFence(fmt.Name);

        void AppendList(string title, IEnumerable<CorpTopPlayerRowVm> rows, bool alwaysAmount = false)
        {
            sb.AppendLine(plain ? title : fmt.Bold(title));
            // See BuildMonthlySummaryExport: only Slack's fenced box replaces the rule.
            if (fmt.Name != "Slack") sb.AppendLine(new string('=', Math.Max(title.Length, 32)));
            if (open.Length > 0) sb.AppendLine(open);
            foreach (var r in rows)
                sb.AppendLine(PaddedRow(Cells(r, alwaysAmount), widths));
            if (close.Length > 0) sb.AppendLine(close);
            sb.AppendLine();
        }

        sb.AppendLine(plain ? header : fmt.Bold(header));
        sb.AppendLine(new string('=', Math.Max(header.Length, 32)));
        sb.AppendLine();

        // ⚠️ The headings the settings tab defines, not five literals. A list renamed there
        // has to be renamed everywhere it appears, or the export and the scheduled post
        // would call the same table two different things.
        //
        // No month suffix here: this export already opens with the corp and the month, and
        // it is copied as one block rather than split into separate Slack boxes.
        AppendList(_titles.Top10Title("ratting"),  TopRatters);
        AppendList(_titles.Top10Title("mining"),   TopMiners);
        AppendList(_titles.Top10Title("kills"),    TopKillers, alwaysAmount: true);
        AppendList(_titles.Top10Title("solokills"), TopSoloKillers, alwaysAmount: true);
        AppendList(_titles.Top10Title("projects"), TopContributors);
        AppendList(_titles.Top10Title("industry"), TopIndustry);

        var body = sb.ToString().TrimEnd();
        // See BuildMonthlySummaryExport: Plain Text's Finalize also collapses runs of
        // spaces, which would flatten the padded name column.
        return plain ? body : fmt.Finalize(body);
    }

    private async Task SwitchTop10PeriodAsync(long corpId, CancellationToken ct)
    {
        ClearTop10Lists();
        IsTop10Loading = true;
        try
        {
            var (since, until) = GetTop10DateRange();
            await LoadAllTop10Async(corpId, _excludeSvc.GetExcludeIds(), since, until, ct);
        }
        catch (OperationCanceledException) { /* user switched month again — discard */ }
        catch (Exception ex)
        {
            _errorLogger?.Log("CorpActivityViewModel", "Top 10 switch", ex);
        }
        finally
        {
            IsTop10Loading = false;
        }
    }

    private async Task LoadAllTop10Async(long corpId, IReadOnlySet<long> excludeIds,
        DateTimeOffset since, DateTimeOffset until, CancellationToken ct = default)
    {
        List<RankedPlayerRow> rattingRows  = [];
        List<RankedPlayerRow> industryRows = [];
        List<RankedPlayerRow> killerRows   = [];
        List<RankedPlayerRow> soloRows     = [];
        List<RankedPlayerRow> minerRows    = [];
        List<(long CharacterId, string Name, decimal IskPayout, double Percent)> contribRows = [];

        try { rattingRows  = await _service.GetTopRattersAsync(corpId, since, until, excludeIds, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { StepFailed("Top10 ratters", CorpText.StepTop10Ratters, ex); }

        try { industryRows = await _service.GetTopIndustryAsync(corpId, since, until, excludeIds, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { StepFailed("Top10 industry", CorpText.StepTop10Industry, ex); }

        try { killerRows   = await _service.GetTopKillersAsync(corpId, since, until, excludeIds, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { StepFailed("Top10 killers", CorpText.StepTop10Killers, ex); }

        try { soloRows     = await _service.GetTopSoloKillersAsync(corpId, since, until, excludeIds, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { StepFailed("Top10 solo killers", CorpText.StepTop10SoloKillers, ex); }

        try { minerRows   = await _service.GetTopMinersAsync(corpId, since, until, excludeIds, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { StepFailed("Top10 miners", CorpText.StepTop10Miners, ex); }

        try { contribRows  = await _service.GetTopProjectContributorsAsync(corpId, since, until, excludeIds, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { StepFailed("Top10 contributors", CorpText.StepTop10Contributors, ex); }

        var walletIds  = rattingRows.Concat(industryRows).Concat(killerRows).Concat(soloRows)
                                    .Select(r => r.CharacterId);
        var allNames   = await _service.ResolveNamesAsync(walletIds, ct);
        string Resolve(long id) => allNames.TryGetValue(id, out var n) ? n : id.ToString();

        PopulateTopList(TopRatters,  rattingRows,  Resolve, isCount: false);
        PopulateTopList(TopIndustry, industryRows, Resolve, isCount: false);
        PopulateTopList(TopKillers,  killerRows,   Resolve, isCount: true);
        PopulateTopList(TopSoloKillers, soloRows,  Resolve, isCount: true);

        var minerNames = await _service.ResolveNamesAsync(minerRows.Select(r => r.CharacterId), ct);
        string ResolveMiner(long id) => minerNames.TryGetValue(id, out var n) ? n : id.ToString();
        PopulateTopList(TopMiners, minerRows, ResolveMiner, isCount: false);

        TopContributors.Clear();
        for (int i = 0; i < contribRows.Count; i++)
        {
            var (charId, name, iskPayout, pct) = contribRows[i];
            int rank = contribRows.Count(r => r.IskPayout > iskPayout) + 1;
            TopContributors.Add(new CorpTopPlayerRowVm(rank, name, iskPayout, isCount: false, pct, charId));
        }
    }

    private async Task LoadMiningLedgerAsync(long corpId, CancellationToken ct = default)
    {
        var since = AppClock.UtcNow.AddDays(-SelectedMiningPeriod.Days);
        var rows  = await _service.GetMiningLedgerAsync(corpId, since, ct);
        if (_yields is not null) YieldsText = YieldText.InUse(await _yields.LoadAsync(ct));
        MiningLedgerRows.Clear();
        foreach (var r in rows.OrderByDescending(r => r.ReprocessedValue))
            MiningLedgerRows.Add(new MiningLedgerRowVm(r));
        HasMiningData = MiningLedgerRows.Count > 0;

        MiningDetailRows.Clear();
        foreach (var r in rows.OrderByDescending(r => r.Date))
            MiningDetailRows.Add(new MiningLedgerRowVm(r));
    }

    private async Task LoadRattingTabAsync(long corpId, CancellationToken ct = default)
    {
        var since    = AppClock.UtcNow.AddDays(-SelectedRattingPeriod.Days);
        var gridRows = await _service.GetRattingTaxPayersAsync(corpId, since, AppClock.UtcNow, ct);
        RattingTaxRows.Clear();
        foreach (var r in gridRows) RattingTaxRows.Add(new TaxPayerRowVm(r));

        var chartRows = await _service.GetDailyRattingTaxAsync(corpId, SelectedRattingPeriod.Days, ct);
        (RattingDailySeries, RattingDailyXAxes, RattingDailyYAxes) =
            BuildTaxChart(chartRows, new SKColor(110, 190, 100));

        var detailRows = await _service.GetRattingJournalAsync(corpId, since, ct);
        RattingDetailRows.ResetTo(detailRows.Select(r => new WalletDetailRowVm(r)));
    }

    private async Task LoadDonationTabAsync(long corpId, CancellationToken ct = default)
    {
        var since    = AppClock.UtcNow.AddDays(-SelectedDonationPeriod.Days);
        var gridRows = await _service.GetDonationPayersAsync(corpId, since, AppClock.UtcNow, ct);
        DonationRows.Clear();
        foreach (var r in gridRows) DonationRows.Add(new TaxPayerRowVm(r));

        var chartRows = await _service.GetDailyDonationsAsync(corpId, SelectedDonationPeriod.Days, ct);
        (DonationDailySeries, DonationDailyXAxes, DonationDailyYAxes) =
            BuildTaxChart(chartRows, new SKColor(100, 160, 210));

        var detailRows = await _service.GetDonationJournalAsync(corpId, since, ct);
        DonationDetailRows.ResetTo(detailRows.Select(r => new WalletDetailRowVm(r)));
    }

    private async Task LoadIndustryTabAsync(long corpId, CancellationToken ct = default)
    {
        var since    = AppClock.UtcNow.AddDays(-SelectedIndustryPeriod.Days);
        var gridRows = await _service.GetIndustryTaxPayersAsync(corpId, since, AppClock.UtcNow, ct);
        IndustryTaxRows.Clear();
        foreach (var r in gridRows) IndustryTaxRows.Add(new TaxPayerRowVm(r));

        var chartRows = await _service.GetDailyIndustryTaxAsync(corpId, SelectedIndustryPeriod.Days, ct);
        (IndustryDailySeries, IndustryDailyXAxes, IndustryDailyYAxes) =
            BuildTaxChart(chartRows, new SKColor(200, 140, 60));

        var detailRows = await _service.GetIndustryJournalAsync(corpId, since, ct);
        IndustryDetailRows.ResetTo(detailRows.Select(r => new WalletDetailRowVm(r)));
    }

    private async Task LoadIncomeByTypeAsync(long corpId, CancellationToken ct = default)
    {
        var rows = await _service.GetIncomeByTypeAsync(corpId, SelectedIncomePeriod.Days, ct);
        IncomeTypeRows.Clear();
        foreach (var r in rows) IncomeTypeRows.Add(new WalletTypeRowVm(r));
        SyncTypeChoices(IncomeTypeChoices, rows, ref _selectedIncomeType, nameof(SelectedIncomeType));
        BuildTypeBarChart(rows, new SKColor(106, 170, 136),
            out var series, out var xAxes, out var yAxes);
        IncomeSeries = series;
        IncomeXAxes  = xAxes;
        IncomeYAxes  = yAxes;

        await LoadIncomeDetailAsync(corpId, ct);
    }

    private async Task LoadExpenseByTypeAsync(long corpId, CancellationToken ct = default)
    {
        var rows = await _service.GetExpenseByTypeAsync(corpId, SelectedExpensePeriod.Days, ct);
        ExpenseTypeRows.Clear();
        foreach (var r in rows) ExpenseTypeRows.Add(new WalletTypeRowVm(r));
        SyncTypeChoices(ExpenseTypeChoices, rows, ref _selectedExpenseType, nameof(SelectedExpenseType));
        BuildTypeBarChart(rows, new SKColor(204, 119, 102),
            out var series, out var xAxes, out var yAxes);
        ExpenseSeries = series;
        ExpenseXAxes  = xAxes;
        ExpenseYAxes  = yAxes;

        await LoadExpenseDetailAsync(corpId, ct);
    }

    // ── Income / expense detail, filtered ────────────────────────────────────
    //
    // ⚠️ Built off the UI thread and pushed in one reset. The old Clear() plus an Add() per row
    // raised a change notification for every line, which the grid answered by laying out again.
    // Tolerable at the five hundred rows the query used to cap at; at the two hundred thousand a
    // real corp quarter holds it is the worklist freeze all over again.
    private async Task LoadIncomeDetailAsync(long corpId, CancellationToken ct = default)
    {
        var rows = await _service.GetIncomeJournalAsync(
            corpId, SelectedIncomePeriod.Days, SelectedIncomeType?.RefType, ct);

        var vms = await Task.Run(() => Filter(rows, IncomeNameFilter), ct);
        IncomeDetailRows.ResetTo(vms);
        IncomeDetailCount = vms.Count;
    }

    private async Task LoadExpenseDetailAsync(long corpId, CancellationToken ct = default)
    {
        var rows = await _service.GetExpenseJournalAsync(
            corpId, SelectedExpensePeriod.Days, SelectedExpenseType?.RefType, ct);

        var vms = await Task.Run(() => Filter(rows, ExpenseNameFilter), ct);
        ExpenseDetailRows.ResetTo(vms);
        ExpenseDetailCount = vms.Count;
    }

    /// <summary>
    /// ⚠️ The name filter stays in memory while the type filter went into the query. The name
    /// is not a column — it is resolved from a party id after the rows are read — so there
    /// is nothing in SQL to match on. The type filter is what keeps the set small enough for that
    /// to be cheap.
    /// </summary>
    private static List<WalletDetailRowVm> Filter(List<WalletDetailRow> rows, string? name)
    {
        var vms = rows.Select(r => new WalletDetailRowVm(r));
        if (!string.IsNullOrWhiteSpace(name))
        {
            // What the grid shows, or the English — an NPC party reads in the interface language.
            var needle = name.Trim();
            vms = vms.Where(v => v.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                              || v.EnglishName.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }
        return vms.ToList();
    }

    /// <summary>
    /// Rebuilds a type dropdown from the types actually present, keeping the current choice where
    /// it still exists.
    ///
    /// <para>⚠️ Assigned through the backing field, not the property. The setter reloads the
    /// grid, and doing that from inside the load that is already running would queue a second
    /// pass for the same data on every refresh.</para>
    /// </summary>
    private void SyncTypeChoices(BulkObservableCollection<RefTypeChoice> choices,
                                 List<WalletTypeRow> rows,
                                 ref RefTypeChoice? selected, string propertyName)
    {
        var all   = new RefTypeChoice(null, CorpText.AllTypes);
        var built = new List<RefTypeChoice> { all };
        built.AddRange(rows.Select(r => new RefTypeChoice(r.RefType, FormatRefType(r.RefType)))
                           .DistinctBy(c => c.RefType)
                           .OrderBy(c => c.Label));

        choices.ResetTo(built);

        var current = selected;   // ref cannot be captured by the lambda below
        var keep = current is null ? all
                 : built.FirstOrDefault(c => c.RefType == current.RefType) ?? all;

        selected = keep;
        this.RaisePropertyChanged(propertyName);
    }

    private static void BuildTypeBarChart(List<WalletTypeRow> rows, SKColor color,
        out IEnumerable<ISeries> series, out IEnumerable<Axis> xAxes, out IEnumerable<Axis> yAxes)
    {
        if (rows.Count == 0) { series = []; xAxes = []; yAxes = []; return; }

        var labels  = rows.Select(r => FormatRefType(r.RefType)).ToArray();
        var amounts = rows.Select(r => (double)r.Amount).ToArray();

        series = [
            new ColumnSeries<double>
            {
                Name   = CorpText.SeriesAmount,
                Values = amounts,
                Fill   = new SolidColorPaint(color),
                YToolTipLabelFormatter = p => IskText.Short(p.Coordinate.PrimaryValue),
            }
        ];
        xAxes = [
            new Axis
            {
                Labels          = labels,
                LabelsRotation  = -35,
                TextSize        = FontSizes.Small,
                LabelsPaint     = ChartPaint.Labels,
                SeparatorsPaint = ChartPaint.Separators,
            }
        ];
        yAxes = [
            new Axis
            {
                TextSize        = FontSizes.Small,
                MinLimit        = 0,
                LabelsPaint     = ChartPaint.Labels,
                SeparatorsPaint = ChartPaint.Separators,
                Labeler         = v => IskText.Axis(v),
            }
        ];
    }

    private async Task Load24hActivityAsync(long corpId, CancellationToken ct = default)
    {
        var excludeIds = _excludeSvc.GetExcludeIds();

        Activity24hSummary summary = new(0, 0, 0);
        List<Activity24hPlayerRow> ratters  = [];
        List<Activity24hPlayerRow> industry = [];
        List<Activity24hPlayerRow> miners   = [];
        List<Activity24hKillRow>   kills    = [];

        try { summary  = await _service.Get24hSummaryAsync(corpId, ct); }
        catch (Exception ex) { StepFailed("24h summary", CorpText.Step24hSummary, ex); }

        try { ratters  = await _service.Get24hTopRattersAsync(corpId,  excludeIds, ct); }
        catch (Exception ex) { StepFailed("24h ratters", CorpText.Step24hRatters, ex); }

        try { industry = await _service.Get24hTopIndustryAsync(corpId, excludeIds, ct); }
        catch (Exception ex) { StepFailed("24h industry", CorpText.Step24hIndustry, ex); }

        try { miners   = await _service.Get24hTopMinersAsync(corpId,   excludeIds, ct); }
        catch (Exception ex) { StepFailed("24h miners", CorpText.Step24hMiners, ex); }

        try { kills    = await _service.Get24hKillsAsync(corpId, ct); }
        catch (Exception ex) { StepFailed("24h kills", CorpText.Step24hKills, ex); }

        Activity24hPlayerCountText = summary.PlayerCount.ToString("N0");
        Activity24hIncomeText      = IskText.Short(summary.TotalIncome);
        Activity24hExpenseText     = IskText.Short(summary.TotalExpense);

        Activity24hRatters.Clear();
        foreach (var r in ratters)  Activity24hRatters.Add(new Activity24hPlayerRowVm(r));

        Activity24hIndustry.Clear();
        foreach (var r in industry) Activity24hIndustry.Add(new Activity24hPlayerRowVm(r));

        Activity24hMiners.Clear();
        foreach (var r in miners)   Activity24hMiners.Add(new Activity24hPlayerRowVm(r));

        Activity24hKills.Clear();
        foreach (var r in kills) Activity24hKills.Add(new Activity24hKillRowVm(r));
        _ = Task.WhenAll(Activity24hKills.Select(k => k.LoadImagesAsync()));
    }

    /// <summary>
    /// The name of an ESI wallet journal ref type.
    ///
    /// <para>⚠️ The ref type is ESI's key and stays the key; only the words are looked up. The
    /// common ones have labels a translation can carry. The rest — ESI knows well over a hundred —
    /// are spelled out from the key, in English, rather than shown as "bounty_prizes".</para>
    /// </summary>
    internal static string FormatRefType(string r) => RefTypes.Label(r);

    private static (ISeries[] Series, Axis[] XAxes, Axis[] YAxes) BuildTaxChart(
        List<DailyAmountRow> rows, SKColor color)
    {
        if (rows.Count == 0) return ([], [], []);

        ISeries[] series =
        [
            new LineSeries<DateTimePoint>
            {
                Name           = CorpText.SeriesTotal,
                Values         = rows.Select(r => new DateTimePoint(
                                     DateTime.Parse(r.Day), (double)r.Amount)).ToList(),
                Stroke         = new SolidColorPaint(color) { StrokeThickness = 2 },
                Fill           = null,
                GeometrySize   = 0,
                GeometryFill   = null,
                GeometryStroke = null,
                LineSmoothness = 0,
                YToolTipLabelFormatter = p => IskText.Short(p.Coordinate.PrimaryValue),
            }
        ];
        var (xAxes, yAxes) = BuildChartAxes(rows.Count);
        return (series, xAxes, yAxes);
    }

    private async Task LoadKillsTabAsync(long corpId, CancellationToken ct)
    {
        var days     = _selectedKillGridPeriod?.Days ?? 30;
        var charRows = await _service.GetKillCharactersAsync(corpId, days, ct);
        var allIds   = charRows.Select(r => r.CharacterId).ToList();
        var names    = allIds.Count > 0
            ? await _service.ResolveNamesAsync(allIds, ct)
            : new Dictionary<long, string>();

        KillCharRows.Clear();
        foreach (var r in charRows)
        {
            var name = names.TryGetValue(r.CharacterId, out var n) ? n : string.Format(CorpText.FallbackCharacterName, r.CharacterId);
            KillCharRows.Add(new CorpKillCharRowVm(r, name));
        }
        HasKillData = KillCharRows.Count > 0;

        var dailyRows = await _service.GetKillDailyAsync(corpId, days, ct);
        BuildKillChart(dailyRows);

        var killDetail = await _service.GetKillsForPeriodAsync(corpId, days, ct);
        KillDetailRows.Clear();
        foreach (var r in killDetail)
        {
            var vm = new Activity24hKillRowVm(r);
            KillDetailRows.Add(vm);
        }
        _ = Task.WhenAll(KillDetailRows.Select(k => k.LoadImagesAsync()));
    }

    private void BuildKillChart(List<KillDayRow> rows)
    {
        if (rows.Count == 0) { KillDailySeries = []; KillDailyXAxes = []; KillDailyYAxes = []; return; }

        var labels = rows.Select(r => r.Day).ToArray();
        var killVals  = rows.Select(r => (double)r.Kills).ToArray();
        var lossVals  = rows.Select(r => (double)r.Losses).ToArray();

        KillDailySeries =
        [
            new LineSeries<double>
            {
                Name = CorpText.SeriesKills, Values = killVals,
                Stroke = new SolidColorPaint(new SKColor(106, 170, 136), 2),
                Fill   = null, GeometrySize = 0, EasingFunction = null,
            },
            new LineSeries<double>
            {
                Name = CorpText.SeriesLosses, Values = lossVals,
                Stroke = new SolidColorPaint(new SKColor(204, 100, 100), 2),
                Fill   = null, GeometrySize = 0, EasingFunction = null,
            },
        ];
        KillDailyXAxes =
        [
            new Axis
            {
                Labels = labels, LabelsRotation = -45,
                TextSize = FontSizes.Small,
                SeparatorsPaint = ChartPaint.Separators,
                LabelsPaint     = ChartPaint.FaintLabels,
            }
        ];
        KillDailyYAxes =
        [
            new Axis
            {
                TextSize    = FontSizes.Small,
                MinLimit    = 0,
                LabelsPaint = ChartPaint.FaintLabels,
                SeparatorsPaint = ChartPaint.Separators,
            }
        ];
    }

    private async Task LoadMonthlyActivityAsync(long corpId, CancellationToken ct)
    {
        var rows = await _service.GetMonthlyActivityAsync(corpId, 12, ct);
        MonthlyActivityRows.Clear();
        foreach (var r in rows) MonthlyActivityRows.Add(new MonthlyActivityRowVm(r));
        HasMonthlyData = MonthlyActivityRows.Count > 0;
        BuildMonthlyCharts(rows);
    }

    /// <summary>
    /// Binds the four monthly trend charts.
    ///
    /// <para>⚠️ What they PLOT lives in CorpTrendChartReport, not here. A scheduled post draws
    /// the same series to a PNG, and a chart that disagreed with the screen it is named after
    /// would be worse than no chart at all.</para>
    ///
    /// <para>Each has an X axis of its own though all plot the same twelve months: an axis owns
    /// its paints, and a paint carries state tied to the canvas it draws on.</para>
    /// </summary>
    private void BuildMonthlyCharts(List<MonthlyActivityRow> rows)
    {
        var isk     = CorpTrendChartReport.IskTrends(rows);
        var kills   = CorpTrendChartReport.KillTrends(rows);
        var mined   = CorpTrendChartReport.MiningTrends(rows);
        var players = CorpTrendChartReport.PlayerTrends(rows);

        MonthlyIskSeries = isk?.Series ?? [];
        MonthlyIskXAxes  = Chrome(isk?.XAxes);
        MonthlyIskYAxes  = Chrome(isk?.YAxes);

        MonthlyKillSeries = kills?.Series ?? [];
        MonthlyKillXAxes  = Chrome(kills?.XAxes);
        MonthlyKillYAxes  = Chrome(kills?.YAxes);

        MonthlyMineSeries = mined?.Series ?? [];
        MonthlyMineXAxes  = Chrome(mined?.XAxes);
        MonthlyMineYAxes  = Chrome(mined?.YAxes);

        MonthlyPlayerSeries = players?.Series ?? [];
        MonthlyPlayerXAxes  = Chrome(players?.XAxes);
        MonthlyPlayerYAxes  = Chrome(players?.YAxes);
    }

    /// <summary>
    /// Repaints an axis for the screen, leaving what it plots alone.
    ///
    /// <para>⚠️ CorpTrendChartReport draws for a PNG posted to Slack, so its axes carry fixed dark
    /// greys — right on that canvas, and dark-on-light here the moment somebody picks a light
    /// theme. Only the chrome is touched: the series colours are data, and they are the same on
    /// screen as in the post.</para>
    ///
    /// <para>⚠️ Going through ChartPaint is also what REGISTERS these paints, which is the only
    /// way ChartPaint.Restyle() can find them again when the theme changes later.</para>
    /// </summary>
    private static Axis[] Chrome(Axis[]? axes)
    {
        foreach (var axis in axes ?? [])
        {
            if (axis.LabelsPaint is not null) axis.LabelsPaint = ChartPaint.Labels;

            // A transparent separator is a deliberate "draw nothing" on a secondary axis, so that
            // it does not lay a second grid over the first one's. Repainting it would undo that.
            if (axis.SeparatorsPaint is SolidColorPaint { Color.Alpha: > 0 })
                axis.SeparatorsPaint = ChartPaint.Separators;
        }

        return axes ?? [];
    }

    private async Task LoadProjectsAsync(long corpId, CancellationToken ct)
    {
        var active  = await _service.GetProjectsActiveAsync(corpId, ct);
        var history = await _service.GetProjectsHistoryAsync(corpId, ct);

        ActiveProjects.Clear();
        foreach (var p in active)  ActiveProjects.Add(new CorpProjectRowVm(p));
        HistoryProjects.Clear();
        foreach (var p in history) HistoryProjects.Add(new CorpProjectRowVm(p));

        HasProjectData = ActiveProjects.Count > 0 || HistoryProjects.Count > 0;

        var sumTotal     = (decimal)active.Sum(p => p.RewardInitial);
        var sumRemaining = (decimal)active.Sum(p => p.RewardRemaining);
        ActiveTotalRewardText     = active.Count > 0 ? IskText.Short(sumTotal)     + " ISK" : "";
        ActiveRemainingRewardText = active.Count > 0 ? IskText.Short(sumRemaining) + " ISK" : "";

        _ = LoadStandingProjectsAsync(corpId, ct);
    }

    private async Task LoadProjectDetailAsync(long corpId, CorpProjectRowVm vm,
        CancellationToken ct = default)
    {
        var p = vm.Source;

        // Common info fields
        ProjectInfoFields.Clear();
        ProjectInfoFields.Add(new(CorpText.FieldName,         p.Name));
        ProjectInfoFields.Add(new(CorpText.FieldState,         vm.State));
        ProjectInfoFields.Add(new(CorpText.FieldType,          FormatConfigType(p.ConfigType)));
        ProjectInfoFields.Add(new(CorpText.FieldCareer,        vm.Career.Length == 0 ? "—" : vm.Career));
        if (p.Created.HasValue)
            ProjectInfoFields.Add(new(CorpText.FieldCreated,   p.Created.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm")));
        ProjectInfoFields.Add(new(CorpText.FieldLastModified, p.LastModified.UtcDateTime.ToString("yyyy-MM-dd HH:mm")));
        if (!string.IsNullOrEmpty(p.CreatorName))
            ProjectInfoFields.Add(new(CorpText.FieldCreator,   p.CreatorName));
        ProjectInfoFields.Add(new(CorpText.FieldProgress,         $"{p.ProgressCurrent:N0} / {p.ProgressDesired:N0}"));
        if (p.RewardInitial > 0)
            ProjectInfoFields.Add(new(CorpText.FieldTotalReward,     IskText.Short((decimal)p.RewardInitial) + " ISK"));
        ProjectInfoFields.Add(new(CorpText.FieldRemainingReward, p.RewardRemaining > 0 ? IskText.Short((decimal)p.RewardRemaining) + " ISK" : "—"));
        if (!string.IsNullOrEmpty(p.Description))
            ProjectInfoFields.Add(new(CorpText.FieldDescription, p.Description));

        // Configuration fields — async, resolves IDs to names
        ProjectConfigFields.Clear();
        HasProjectConfig = false;
        if (!string.IsNullOrWhiteSpace(p.ConfigType) && !string.IsNullOrWhiteSpace(p.ConfigurationJson))
        {
            var authCharId   = SelectedCorp?.AuthCharacterId ?? 0;
            var configFields = await ParseConfigFieldsAsync(p.ConfigType, p.ConfigurationJson, ct, authCharId, corpId);
            foreach (var f in configFields) ProjectConfigFields.Add(f);
            HasProjectConfig = ProjectConfigFields.Count > 0;
        }

        // Contributors with % of target and payout
        var contributors = await _service.GetProjectContributorsAsync(corpId, p.ProjectId, ct);
        var charIds      = contributors.Select(c => c.CharacterId).ToList();
        var charNames    = await _service.ResolveNamesAsync(charIds, ct);

        // Sort by ISK payout desc; fall back to units when no per-contrib reward
        var sorted = p.RewardPerContrib > 0
            ? contributors.OrderByDescending(c => c.Contributed * p.RewardPerContrib).ToList()
            : contributors.OrderByDescending(c => c.Contributed).ToList();

        ProjectContributors.Clear();
        for (int i = 0; i < sorted.Count; i++)
        {
            var c    = sorted[i];
            var name = charNames.TryGetValue(c.CharacterId, out var n) ? n
                     : !string.IsNullOrEmpty(c.Name)                  ? c.Name
                     : c.CharacterId.ToString();
            var pct  = p.ProgressDesired > 0
                     ? $"{(double)c.Contributed / p.ProgressDesired * 100:F1}%"
                     : "—";
            var payout = p.RewardPerContrib > 0
                       ? IskText.Short((decimal)(c.Contributed * p.RewardPerContrib)) + " ISK"
                       : "—";
            ProjectContributors.Add(new(i + 1, name, c.Contributed.ToString("N0"), pct, payout, c.CharacterId));
        }
    }

    internal static string FormatConfigType(string? type) => type switch
    {
        "capture_fw_complex"  => CorpText.ProjectTypeCaptureFwComplex,
        "damage_ship"         => CorpText.ProjectTypeDamageShip,
        "defend_fw_complex"   => CorpText.ProjectTypeDefendFwComplex,
        "deliver_item"        => CorpText.DeliverItem,
        "destroy_npc"         => CorpText.ProjectTypeDestroyNonCapsuleers,
        "destroy_ship"        => CorpText.ProjectTypeDestroyShip,
        "earn_loyalty_points" => CorpText.ProjectTypeEarnLoyaltyPoints,
        "lost_ship"           => CorpText.ProjectTypeLoseShip,
        "manual"              => CorpText.ProjectTypeManual,
        "manufacture_item"    => CorpText.ProjectTypeManufactureItem,
        "mine_material"       => CorpText.ProjectTypeMineMaterial,
        "remote_boost_shield" => CorpText.ProjectTypeRemoteBoostShield,
        "remote_repair_armor" => CorpText.ProjectTypeRemoteRepairArmor,
        "salvage_wreck"       => CorpText.ProjectTypeSalvageWreck,
        "scan_signature"      => CorpText.ProjectTypeScanSignature,
        "ship_insurance"      => CorpText.ProjectTypeShipInsurance,
        "unknown"             => CorpText.ProjectTypeUnknown,
        null or ""            => "—",
        var s                 => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.Replace('_', ' ')),
    };

    private async Task<IReadOnlyList<ProjectFieldVm>> ParseConfigFieldsAsync(
        string configType, string json, CancellationToken ct, long authCharId = 0, long corpId = 0)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            // JSON wraps the inner config under the type key: { "deliver_item": { ... } }
            if (!root.TryGetProperty(configType, out var inner)) return [];

            // ── Collect all IDs for batch name resolution ──────────────────
            var idsToResolve = new HashSet<long>();

            void CollectIds(JsonElement arr, params string[] keys)
            {
                foreach (var el in arr.EnumerateArray())
                    foreach (var key in keys)
                        if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number)
                            idsToResolve.Add(v.GetInt64());
            }

            // items / materials: type_id OR group_id
            if (inner.TryGetProperty("items",           out var items))    CollectIds(items,    "type_id", "group_id");
            if (inner.TryGetProperty("materials",       out var mats))     CollectIds(mats,     "type_id", "group_id");
            if (inner.TryGetProperty("ships",           out var ships))    CollectIds(ships,    "type_id");

            // locations: solar_system_id | constellation_id | region_id
            if (inner.TryGetProperty("locations",       out var locs))     CollectIds(locs,     "solar_system_id", "constellation_id", "region_id");
            if (inner.TryGetProperty("docking_locations", out var dlocs))  CollectIds(dlocs,    "station_id", "structure_id");

            // identities: character_id | corporation_id | alliance_id | faction_id
            if (inner.TryGetProperty("identities",      out var idents))   CollectIds(idents,   "character_id", "corporation_id", "alliance_id", "faction_id");
            if (inner.TryGetProperty("factions",        out var facs))     CollectIds(facs,     "faction_id");
            if (inner.TryGetProperty("corporations",    out var corps))    CollectIds(corps,    "corporation_id");

            // office_id → resolve to location_id via corp office map so we can name it
            var officeToLocation = new Dictionary<long, long>();
            if (inner.TryGetProperty("office_id", out var oid) && oid.ValueKind == JsonValueKind.Number)
            {
                var officeId = oid.GetInt64();
                if (corpId > 0)
                {
                    var officeMap = await _service.GetCorpOfficeMapAsync(corpId, ct);
                    if (officeMap.TryGetValue(officeId, out var locId))
                    {
                        officeToLocation[officeId] = locId;
                        idsToResolve.Add(locId);
                    }
                    else
                    {
                        idsToResolve.Add(officeId);
                    }
                }
                else
                {
                    idsToResolve.Add(officeId);
                }
            }

            // ── Resolve all IDs in one batch ───────────────────────────────
            var names = idsToResolve.Count > 0
                ? await _service.ResolveNamesAsync(idsToResolve, ct, authCharId)
                : new Dictionary<long, string>();

            string Resolve(long id) => names.TryGetValue(id, out var n) ? n
                : id > 1_000_000_000_000L ? string.Format(CorpText.FallbackStructureName, id)
                : id.ToString();

            // The office's station in the interface language; a structure, or an office no map
            // resolved, reads as it came.
            string ResolveOfficeId(long officeId)
            {
                var targetId = officeToLocation.TryGetValue(officeId, out var locId) ? locId : officeId;
                return SdeNames.Location(targetId, Resolve(targetId));
            }

            // An id's name as the panel shows it: an SDE entity's or an NPC station's in the
            // interface language, told apart by the key that holds the id. Players, their
            // corporations and alliances, and structures read as they were resolved.
            string Shown(string key, long id) => key switch
            {
                "type_id"          => SdeNames.Type(id, Resolve(id)),
                "group_id"         => SdeNames.Group(id, Resolve(id)),
                "solar_system_id"  => SdeNames.SolarSystem(id, Resolve(id)),
                "constellation_id" => SdeNames.Constellation(id, Resolve(id)),
                "region_id"        => SdeNames.Region(id, Resolve(id)),
                "faction_id"       => SdeNames.Faction(id, Resolve(id)),
                "corporation_id"   => SdeNames.NpcCorporation(id, Resolve(id)),
                "character_id"     => SdeNames.Agent(id, Resolve(id)),
                "station_id"       => SdeNames.Station(id, Resolve(id)),
                _                  => Resolve(id),
            };

            // Resolve an array where each element has one of several possible ID keys
            string ResolveList(JsonElement arr, params string[] keys)
            {
                var parts = arr.EnumerateArray().Select(el =>
                {
                    foreach (var key in keys)
                        if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number)
                            return Shown(key, v.GetInt64());
                    return null;
                }).Where(s => s is not null);
                return string.Join(", ", parts);
            }

            // Docking locations: try station_id then structure_id; both now in the names dict
            string ResolveDockingList(JsonElement arr)
            {
                var parts = arr.EnumerateArray().Select(el =>
                {
                    if (el.TryGetProperty("station_id",   out var s)) return Shown("station_id", s.GetInt64());
                    if (el.TryGetProperty("structure_id",  out var r)) return Resolve(r.GetInt64());
                    return null;
                }).Where(s => s is not null);
                return string.Join(", ", parts);
            }

            // ── Build fields per type ──────────────────────────────────────
            var fields = new List<ProjectFieldVm>();

            void AddLocations(JsonElement? el = null)
            {
                var arr = el ?? (inner.TryGetProperty("locations", out var l) ? l : (JsonElement?)null);
                if (arr is null) return;
                var val = ResolveList(arr.Value, "solar_system_id", "constellation_id", "region_id");
                if (!string.IsNullOrEmpty(val)) fields.Add(new(CorpText.ConfigLocations, val));
            }

            void AddIdentities(string label)
            {
                if (!inner.TryGetProperty("identities", out var arr) || arr.GetArrayLength() == 0) return;
                var val = ResolveList(arr, "character_id", "corporation_id", "alliance_id", "faction_id");
                if (!string.IsNullOrEmpty(val)) fields.Add(new(label, val));
            }

            switch (configType)
            {
                case "deliver_item":
                    if (inner.TryGetProperty("items", out var dItems) && dItems.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigItems, ResolveList(dItems, "type_id", "group_id")));
                    // Modern API: docking_locations (structure/station); legacy: office_id
                    if (inner.TryGetProperty("docking_locations", out var dDock) && dDock.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigDestinations, ResolveDockingList(dDock)));
                    else if (inner.TryGetProperty("office_id", out var oId) && oId.ValueKind == JsonValueKind.Number)
                        fields.Add(new(CorpText.ConfigDestination, ResolveOfficeId(oId.GetInt64())));
                    break;

                case "manufacture_item":
                    if (inner.TryGetProperty("items", out var mfItems) && mfItems.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigItems, ResolveList(mfItems, "type_id", "group_id")));
                    if (inner.TryGetProperty("docking_locations", out var mfDock) && mfDock.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigLocations, ResolveDockingList(mfDock)));
                    if (inner.TryGetProperty("owner", out var owner))
                        fields.Add(new(CorpText.ConfigOwner, owner.GetString() ?? "—"));
                    break;

                case "destroy_npc":
                    AddLocations();
                    break;

                case "destroy_ship":
                    AddLocations();
                    if (inner.TryGetProperty("ships", out var dsShips) && dsShips.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigShipTypes, ResolveList(dsShips, "type_id")));
                    AddIdentities(CorpText.ConfigTargets);
                    break;

                case "damage_ship":
                    AddLocations();
                    AddIdentities(CorpText.ConfigTargets);
                    break;

                case "lost_ship":
                    if (inner.TryGetProperty("ships", out var lsShips) && lsShips.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigShipTypes, ResolveList(lsShips, "type_id")));
                    AddLocations();
                    AddIdentities(CorpText.ConfigKilledBy);
                    break;

                case "ship_insurance":
                    if (inner.TryGetProperty("conflict_type", out var ct2))
                        fields.Add(new(CorpText.ConfigConflictType, ct2.GetString() ?? "—"));
                    AddLocations();
                    AddIdentities(CorpText.ConfigKilledBy);
                    break;

                case "mine_material":
                    AddLocations();
                    if (inner.TryGetProperty("materials", out var mineMats) && mineMats.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigMaterials, ResolveList(mineMats, "type_id", "group_id")));
                    break;

                case "salvage_wreck":
                    AddLocations();
                    break;

                case "scan_signature":
                    AddLocations();
                    // signature_type_id is an attribute ID — not resolvable via /universe/names/
                    if (inner.TryGetProperty("signatures", out var sigs) && sigs.GetArrayLength() > 0)
                    {
                        var sigIds = string.Join(", ", sigs.EnumerateArray()
                            .Where(el => el.TryGetProperty("signature_type_id", out _))
                            .Select(el => el.GetProperty("signature_type_id").GetInt64().ToString()));
                        if (!string.IsNullOrEmpty(sigIds)) fields.Add(new(CorpText.ConfigSignatureTypes, sigIds));
                    }
                    break;

                case "capture_fw_complex":
                case "defend_fw_complex":
                    AddLocations();
                    if (inner.TryGetProperty("factions", out var fwFacs) && fwFacs.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigFactions, ResolveList(fwFacs, "faction_id")));
                    // archetype_id is a game-internal ID not resolvable via /universe/names/
                    if (inner.TryGetProperty("archetypes", out var arcs) && arcs.GetArrayLength() > 0)
                    {
                        var arcIds = string.Join(", ", arcs.EnumerateArray()
                            .Where(el => el.TryGetProperty("archetype_id", out _))
                            .Select(el => el.GetProperty("archetype_id").GetInt64().ToString()));
                        if (!string.IsNullOrEmpty(arcIds)) fields.Add(new(CorpText.ConfigArchetypes, arcIds));
                    }
                    break;

                case "remote_boost_shield":
                case "remote_repair_armor":
                    AddLocations();
                    AddIdentities(CorpText.ConfigTargets);
                    break;

                case "earn_loyalty_points":
                    if (inner.TryGetProperty("corporations", out var lpCorps) && lpCorps.GetArrayLength() > 0)
                        fields.Add(new(CorpText.ConfigCorporations, ResolveList(lpCorps, "corporation_id")));
                    break;

                case "manual":
                    // No configuration fields
                    break;

                case "unknown":
                    if (inner.TryGetProperty("type", out var uType))
                        fields.Add(new(CorpText.ConfigSubType, uType.GetString() ?? "—"));
                    break;

                default:
                    // Future unknown type — render all non-empty fields generically
                    foreach (var prop in inner.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            fields.Add(new(prop.Name, prop.Value.GetString() ?? ""));
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() > 0)
                        {
                            var vals = prop.Value.EnumerateArray().Select(el =>
                                el.ValueKind == JsonValueKind.Object
                                    ? string.Join("/", el.EnumerateObject()
                                        .Where(p => p.Value.ValueKind == JsonValueKind.Number)
                                        .Select(p => Shown(p.Name, p.Value.GetInt64())))
                                    : el.ToString());
                            var joined = string.Join(", ", vals.Where(v => !string.IsNullOrEmpty(v)));
                            if (!string.IsNullOrEmpty(joined)) fields.Add(new(prop.Name, joined));
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.Number)
                        {
                            fields.Add(new(prop.Name, Shown(prop.Name, prop.Value.GetInt64())));
                        }
                    }
                    break;
            }

            return fields;
        }
        catch { return []; }
    }

    private static void PopulateTopList(
        ObservableCollection<CorpTopPlayerRowVm> list,
        List<RankedPlayerRow> rows,
        Func<long, string> resolveName,
        bool isCount)
    {
        list.Clear();
        foreach (var r in rows)
            list.Add(new CorpTopPlayerRowVm(r.Rank, resolveName(r.CharacterId), r.Amount, isCount, r.Percent, r.CharacterId));
    }

    // ── Standing projects load ─────────────────────────────────────────────────

    private async Task LoadStandingProjectsAsync(long corpId, CancellationToken ct = default)
    {
        IsLoadingMaintain = true;
        try
        {
            _standingProjectCache = await _service.GetStandingProjectsAsync(corpId, ct);
            var rows = await _service.BuildMaintainGridRowsAsync(corpId, ct);
            StandingProjectRows.Clear();
            foreach (var r in rows)
                StandingProjectRows.Add(new StandingProjectRowVm(r,
                    dbId => { _ = EditStandingProjectAsync(dbId); },
                    dbId => { _ = DeleteStandingProjectAsync(dbId); }));
        }
        catch (Exception ex)
        {
            _errorLogger?.Log("CorpActivityViewModel", "Maintain load", ex);
            Status = string.Format(CorpText.StatusMaintainLoadFailed, ex.Message);
        }
        finally { IsLoadingMaintain = false; }
    }

    private async Task AddStandingProjectAsync()
    {
        var corpId = SelectedCorp?.Id;
        if (corpId is null || ShowStandingProjectDialog is null) return;
        var result = await ShowStandingProjectDialog(null);
        if (result is null) return;
        result.CorporationId = (long)corpId;
        await _service.AddStandingProjectAsync(result, CancellationToken.None);
        _ = LoadStandingProjectsAsync((long)corpId, CancellationToken.None);
    }

    private List<CorpStandingProject> _standingProjectCache = [];

    private async Task EditStandingProjectAsync(long dbId)
    {
        var corpId = SelectedCorp?.Id;
        if (corpId is null || ShowStandingProjectDialog is null) return;
        var existing = _standingProjectCache.FirstOrDefault(p => p.Id == dbId)
                       ?? (await _service.GetStandingProjectsAsync((long)corpId, CancellationToken.None))
                              .FirstOrDefault(p => p.Id == dbId);
        if (existing is null) return;
        var result = await ShowStandingProjectDialog(existing);
        if (result is null) return;
        result.Id            = dbId;
        result.CorporationId = (long)corpId;
        result.CreatedAt     = existing.CreatedAt;
        await _service.UpdateStandingProjectAsync(result, CancellationToken.None);
        _ = LoadStandingProjectsAsync((long)corpId, CancellationToken.None);
    }

    private async Task CloneStandingProjectAsync()
    {
        var corpId = SelectedCorp?.Id;
        if (corpId is null || ShowStandingProjectDialog is null || SelectedMaintainRow is null) return;
        var source = _standingProjectCache.FirstOrDefault(p => p.Id == SelectedMaintainRow.DbId)
                     ?? (await _service.GetStandingProjectsAsync((long)corpId, CancellationToken.None))
                            .FirstOrDefault(p => p.Id == SelectedMaintainRow.DbId);
        if (source is null) return;
        var result = await ShowStandingProjectDialog(source);
        if (result is null) return;
        result.CorporationId = (long)corpId;
        await _service.AddStandingProjectAsync(result, CancellationToken.None);
        _ = LoadStandingProjectsAsync((long)corpId, CancellationToken.None);
    }

    private async Task DeleteStandingProjectAsync(long dbId)
    {
        var corpId = SelectedCorp?.Id;
        if (corpId is null || ConfirmDelete is null) return;
        if (!await ConfirmDelete()) return;
        await _service.DeleteStandingProjectAsync(dbId, CancellationToken.None);
        _ = LoadStandingProjectsAsync((long)corpId, CancellationToken.None);
    }
}
