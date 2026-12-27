using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services.Pi;

namespace EveConsole.Services;

/// <summary>How soon something runs out: drawn in the status colours.</summary>
public enum FuelUrgency { None, Fine, Soon, Critical, Out }

/// <summary>A label and its value in one of the detail panel's sections.</summary>
public sealed record CorpStructureField(string Label, string Value, FuelUrgency Urgency = FuelUrgency.None)
{
    public bool IsCritical => Urgency is FuelUrgency.Critical or FuelUrgency.Out;
    public bool IsSoon     => Urgency == FuelUrgency.Soon;
}

/// <summary>What the screens call a structure's states, slots and faults.</summary>
public static class CorpStructureWords
{
    /// <summary>Under this many days left, a structure's fuel shows as running low.</summary>
    public const double SoonDays     = 7;
    /// <summary>Under this many days left, as critical.</summary>
    public const double CriticalDays = 3;

    /// <summary>
    /// The banner over a list that is no longer being read: when it was, why it stopped, and that
    /// what it shows is as it was then. Empty while the list is current, or has nothing in it.
    /// </summary>
    public static string StaleText(CorpListRead read, bool any, string format)
    {
        if (!any || !read.Stale) return "";
        var when = read.ReadAt is { } at ? PiFormat.When(at) : CorpText.CsStaleNever;
        return string.Format(format, when) + " "
             + (read.Denied ? CorpText.CsStaleDenied : CorpText.CsStaleNotRead) + " "
             + CorpText.CsStaleAsThen;
    }

    public static string FitCheckAgainst(CorpFitCheck fc) => fc.FromCopy
        ? string.Format(CorpText.CsCheckAgainstCopy, fc.FitName, fc.FitSource, PiFormat.When(fc.CopiedAt))
        : string.Format(CorpText.CsCheckAgainst, fc.FitName, fc.FitSource);

    /// <summary>A structure against its type's fit, line by line — the detail panel's Fit check
    /// section, and the list's info icon tooltip.</summary>
    public static List<CorpStructureField> FitCheckFields(CorpFitCheck fc)
    {
        string Line(CorpFitShortfall m) =>
            $"{(m.Count > 1 ? string.Format(CorpText.CsCountOf, m.Count, m.Name) : m.Name)} ({BandTitle(m.Band)})";
        string Stock(CorpStockShortfall x) => string.Format(CorpText.CsCheckStock, x.Name,
            x.Have.ToString("N0", CultureInfo.CurrentCulture), x.Want.ToString("N0", CultureInfo.CurrentCulture),
            x.Want > 0 ? (100 * x.Have / x.Want).ToString(CultureInfo.CurrentCulture) : "0");

        var lines = new List<CorpStructureField>();
        if (!fc.Known) lines.Add(new(CorpText.CsCheckLabel, CorpText.CsCheckUnknownLong));
        else if (!fc.HasProblems) lines.Add(new(CorpText.CsCheckLabel, CorpText.CsCheckMatches));
        foreach (var m in fc.Missing)     lines.Add(new(CorpText.CsCheckMissingLabel, Line(m), FuelUrgency.Critical));
        foreach (var m in fc.Wrong)       lines.Add(new(CorpText.CsCheckWrongLabel,   Line(m), FuelUrgency.Critical));
        foreach (var m in fc.Instead)     lines.Add(new(CorpText.CsCheckInsteadLabel, Line(m)));
        foreach (var low in fc.AmmoLow)     lines.Add(new(CorpText.CsCheckAmmoLabel,     Stock(low), FuelUrgency.Soon));
        foreach (var low in fc.FightersLow) lines.Add(new(CorpText.CsCheckFightersLabel, Stock(low), FuelUrgency.Soon));
        return lines;
    }

    // ── Labels ───────────────────────────────────────────────────────────────

    /// <summary>The list's fit column: what is wrong in a few words, and how bad. A module
    /// missing or wrong is a fault; ammo or fighters below the share is running low.</summary>
    public static (string Text, FuelUrgency Urgency) FitSummary(CorpFitCheck? c)
    {
        if (c is null)   return ("", FuelUrgency.None);
        if (!c.Known)    return (CorpText.CsCheckUnknown, FuelUrgency.None);
        if (!c.HasProblems) return (CorpText.CsCheckOk, FuelUrgency.Fine);
        var parts = new List<string>();
        if (c.Missing.Count > 0) parts.Add(string.Format(CorpText.CsCheckMissing, c.Missing.Sum(m => m.Count)));
        if (c.Wrong.Count > 0)   parts.Add(string.Format(CorpText.CsCheckWrong, c.Wrong.Sum(m => m.Count)));
        if (c.AmmoLow.Count > 0)     parts.Add(CorpText.CsCheckAmmo);
        if (c.FightersLow.Count > 0) parts.Add(CorpText.CsCheckFighters);
        return (string.Join(" · ", parts),
                c.Missing.Count + c.Wrong.Count > 0 ? FuelUrgency.Critical : FuelUrgency.Soon);
    }

    public static FuelUrgency UrgencyOf(TimeSpan? left, CorpStructureInfo i)
    {
        if (left is null)
            return i.Kind == CorpStructureKind.Upwell && !i.IsPowered && i.NeedsFuel ? FuelUrgency.Out : FuelUrgency.None;
        if (left <= TimeSpan.Zero)                       return FuelUrgency.Out;
        if (left.Value.TotalDays < CriticalDays)         return FuelUrgency.Critical;
        if (left.Value.TotalDays < SoonDays)             return FuelUrgency.Soon;
        return FuelUrgency.Fine;
    }

    /// <summary>ESI's state words, for Upwell structures and towers alike.</summary>
    public static string StateLabel(string state) => state switch
    {
        "shield_vulnerable"    => CorpText.CsStateShieldVulnerable,
        "armor_vulnerable"     => CorpText.CsStateArmorVulnerable,
        "hull_vulnerable"      => CorpText.CsStateHullVulnerable,
        "armor_reinforce"      => CorpText.CsStateArmorReinforce,
        "hull_reinforce"       => CorpText.CsStateHullReinforce,
        "anchoring"            => CorpText.CsStateAnchoring,
        "anchor_vulnerable"    => CorpText.CsStateAnchorVulnerable,
        "deploy_vulnerable"    => CorpText.CsStateDeployVulnerable,
        "fitting_invulnerable" => CorpText.CsStateFitting,
        "onlining_vulnerable"  => CorpText.CsStateOnlining,
        "online_deprecated"    => CorpText.CsStateOnline,
        "unanchored"           => CorpText.CsStateUnanchored,
        "online"               => CorpText.CsStateOnline,
        "offline"              => CorpText.CsStateOffline,
        "onlining"             => CorpText.CsStateOnlining,
        "reinforced"           => CorpText.CsStateReinforced,
        "unanchoring"          => CorpText.CsStateUnanchoring,
        _                      => state,
    };

    public static string ServiceStateLabel(string state) => state switch
    {
        "online"  => CorpText.CsServiceOnline,
        "offline" => CorpText.CsServiceOffline,
        "cleanup" => CorpText.CsServiceCleanup,
        _         => state,
    };

    public static string RoleLabel(string role) => role switch
    {
        "alliance_member"                  => CorpText.CsRoleAllianceMember,
        "corporation_member"               => CorpText.CsRoleCorporationMember,
        "config_starbase_equipment_role"   => CorpText.CsRoleStarbaseConfig,
        "starbase_fuel_technician_role"    => CorpText.CsRoleFuelTechnician,
        _                                  => role,
    };

    public static string BandTitle(string band) => band switch
    {
        "HiSlot"          => CorpText.CsBandHigh,
        "MedSlot"         => CorpText.CsBandMid,
        "LoSlot"          => CorpText.CsBandLow,
        "RigSlot"         => CorpText.CsBandRig,
        "ServiceSlot"     => CorpText.CsBandService,
        "QuantumCoreRoom" => CorpText.CsBandCore,
        "FighterTube"     => CorpText.CsBandFighterTubes,
        "FighterBay"      => CorpText.CsBandFighterBay,
        "Cargo"           => CorpText.CsBandAmmoHold,
        _                => band,   // a tower's modules come grouped by their group's name
    };

    public static string YesNo(bool b) => b ? CorpText.CsYes : CorpText.CsNo;

    /// <summary>"Running · anarchy 3 (72) · development 2 (40) · 1,250 infomorphs" — a den in a line,
    /// here and on Mercenary Dens.</summary>
    public static string DenLine(string state, int anarchyLevel, long anarchy, int devLevel, long dev, long infomorphs) =>
        string.Format(CorpText.CsDenLine, DenStateLabel(state), Level(anarchyLevel), anarchy, Level(devLevel), dev,
            infomorphs.ToString("N0", CultureInfo.CurrentCulture));

    /// <summary>A den's anarchy or development level, 0–4; "?" when ESI gave none.</summary>
    public static string Level(int level) => level >= 0 ? level.ToString(CultureInfo.CurrentCulture) : "?";

    public static string DenStateLabel(string state) => state switch
    {
        "Running"  => CorpText.CsDenRunning,
        "Paused"   => CorpText.CsDenPaused,
        "Disabled" => CorpText.CsDenDisabled,
        ""         => CorpText.CsSkyNotRead,
        _          => state,
    };

    /// <summary>"3 · 72": a den's level, then the amount out of 100.</summary>
    public static string DenLevel(int level, long amount) => string.Format(CorpText.DenLevelValue, Level(level), amount);

    /// <summary>Where an operation at a den stands.</summary>
    public static string OperationState(string state) => state switch
    {
        "Available" => CorpText.MtoAvailable,
        "Started"   => CorpText.MtoStarted,
        "Completed" => CorpText.MtoCompleted,
        "Expired"   => CorpText.MtoExpired,
        "Removed"   => CorpText.MtoRemoved,
        _           => state,
    };
}
