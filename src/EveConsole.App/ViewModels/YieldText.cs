using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>The reprocessing yields in words, wherever a reprocessed value is shown.</summary>
public static class YieldText
{
    /// <summary>"90.63%", with as many decimals as asked for at the most.</summary>
    public static string Percent(double yield, int decimals = 2) => (yield * 100).ToString("0." + new string('#', decimals)) + "%";

    /// <summary>Which yields they are: "max yields", "your fixed percentages", or whose and where.</summary>
    public static string Of(YieldSet yields) => yields.Source switch
    {
        YieldSource.Fixed     => AssetsText.YieldsFixed,
        YieldSource.Character => string.Format(AssetsText.YieldsCharacter, yields.CharacterName, yields.Facility is { } f ? Facility(f) : ""),
        _                     => AssetsText.YieldsMax,
    };

    /// <summary>A line saying what the reprocessed values on a screen are worked out at. Empty while they aren't known.</summary>
    public static string InUse(YieldSet? yields) => yields is null ? "" : string.Format(AssetsText.YieldsInUse, Of(yields));

    public static string Facility(YieldFacility f) => f.NpcBaseYield is { } npc
        ? string.Format(AssetsText.YieldNpcStation, Percent(npc))
        : string.IsNullOrEmpty(f.ParkName) ? f.Name ?? "" : $"{f.Name} — {f.ParkName}";

    /// <summary>What a line of the yields is about: the skill that refines the ore, or the kind.</summary>
    public static string Of(YieldLine line) => line.SkillTypeId is { } id && line.SkillName is { } skill ? SdeNames.Type(id, skill) : line.Kind switch
    {
        YieldKind.Ore     => SettingsText.YieldOre,
        YieldKind.Ice     => SettingsText.YieldIce,
        YieldKind.MoonOre => SettingsText.YieldMoonOre,
        YieldKind.Gas     => SettingsText.YieldGas,
        _                 => SettingsText.YieldOther,
    };
}
