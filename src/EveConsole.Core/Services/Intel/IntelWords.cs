using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services.Intel;

/// <summary>How far away, in the bands every intel view colours jumps by. Display only.</summary>
public enum IntelJumpBand { Unknown, Here, Near, Mid, Normal, Far }

/// <summary>The words every intel view shares: ages, jumps, and a row's band.</summary>
public static class IntelWords
{
    /// <summary>0 here, 1–2 near, 3–5 mid, 6–10 normal, past 10 far.</summary>
    public static IntelJumpBand Band(int? jumps) => jumps switch
    {
        null   => IntelJumpBand.Unknown,
        0      => IntelJumpBand.Here,
        <= 2   => IntelJumpBand.Near,
        <= 5   => IntelJumpBand.Mid,
        <= 10  => IntelJumpBand.Normal,
        _      => IntelJumpBand.Far,
    };

    /// <summary>"now", "45 s", "3 min", "1 h 5 min".</summary>
    public static string Age(DateTimeOffset at, DateTimeOffset now)
    {
        var seconds = (int)Math.Max(0, (now - at).TotalSeconds);
        var culture = CultureInfo.CurrentCulture;
        return seconds < 10   ? IntelText.AgeNow
             : seconds < 60   ? string.Format(culture, IntelText.AgeSeconds, seconds)
             : seconds < 3600 ? string.Format(culture, IntelText.AgeMinutes, seconds / 60)
             : string.Format(culture, IntelText.AgeHours, seconds / 3600, seconds / 60 % 60);
    }

    /// <summary>The age as a compact badge: "0:53" and "4:10" under ten minutes, then "12m", then "2h".</summary>
    public static string CompactAge(DateTimeOffset at, DateTimeOffset now)
    {
        var seconds = (int)Math.Max(0, (now - at).TotalSeconds);
        var culture = CultureInfo.CurrentCulture;
        return seconds < 600  ? (seconds / 60).ToString(culture) + ":" + (seconds % 60).ToString("00", culture)
             : seconds < 3600 ? string.Format(culture, IntelText.AgeCompactMinutes, seconds / 60)
             : string.Format(culture, IntelText.AgeCompactHours, seconds / 3600);
    }

    /// <summary>A time in EVE time (UTC), as the age badges' tooltips give it.</summary>
    public static string EveTime(DateTimeOffset at) => at.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>An age that may be days: as <see cref="Age"/> within the hour, then "5 h", then "3 d".</summary>
    public static string LongAge(DateTimeOffset at, DateTimeOffset now)
    {
        var span = now - at;
        var culture = CultureInfo.CurrentCulture;
        return span < TimeSpan.FromHours(1) ? Age(at, now)
             : span < TimeSpan.FromHours(48) ? string.Format(culture, IntelText.AgeHoursOnly, (int)span.TotalHours)
             : string.Format(culture, IntelText.AgeDays, (int)span.TotalDays);
    }

    /// <summary>The jumps as the badge shows them: a number, "…" while the walk is not ready, or
    /// nothing when there is nowhere to count from.</summary>
    public static string Jumps(int? jumps, bool pending) =>
        jumps is int j ? j.ToString(CultureInfo.CurrentCulture) : pending ? "…" : "";

    /// <summary>"3 jumps from Pilot A", and "through Thera or Turnur" when the shortest way uses a hole.</summary>
    public static string? JumpsTip(int? jumps, bool viaWormhole, string? from)
    {
        if (jumps is not int j || from is null) return null;
        var culture = CultureInfo.CurrentCulture;
        return viaWormhole ? string.Format(culture, IntelText.JumpsFromViaHole, j, from)
                           : string.Format(culture, IntelText.JumpsFrom, j, from);
    }

    /// <summary>Whose standings gave the colours, for the stripe's tooltip.</summary>
    public static string StandingsTip(IntelStandings standings, long? viewerId) =>
        viewerId is long v && standings.Own(v) is { } own
            ? string.Format(CultureInfo.CurrentCulture, IntelText.StandingsAs, own.Name)
            : IntelText.StandingsAnyCharacter;

    /// <summary>A standings tier as the game names it.</summary>
    public static string TierName(StandingTier tier) => tier switch
    {
        StandingTier.Red       => IntelText.TierRed,
        StandingTier.Orange    => IntelText.TierOrange,
        StandingTier.LightBlue => IntelText.TierLightBlue,
        StandingTier.Blue      => IntelText.TierBlue,
        StandingTier.Own       => IntelText.TierOwn,
        _                      => IntelText.TierNeutral,
    };

    /// <summary>The flags as words, most pressing first, and a camp's own.</summary>
    public static string Flags(int flags, GateCamp? camp = null)
    {
        var words = IntelDisplay.Flags(flags).ToList();
        if (camp is not null)
        {
            if (camp.Smartbomb) words.Add(IntelText.CampSmartbombs);
            if (camp.Hic) words.Add(IntelText.CampHic);
            else if (camp.Interdictor) words.Add(IntelText.CampDictor);
            if (camp.Bubble && !words.Contains(MapText.IntelFlagBubbles)) words.Add(MapText.IntelFlagBubbles);
        }
        return string.Join(", ", words.Distinct());
    }

    /// <summary>"Last seen in X, 3 h ago · Sabre · Reported", from the pilot's last-seen row.</summary>
    public static string LastSeen(EveConsole.Models.IntelLastSeen row, string system, DateTimeOffset now)
    {
        var at = IntelSnapshotBuilder.TryParse(row.SeenAt, out var t) ? t : now;
        var parts = new List<string>
        {
            string.Format(CultureInfo.CurrentCulture, IntelText.PilotLastSeen, system, LongAge(at, now)),
        };
        if (row.ShipTypeId is > 0 and int type) parts.Add(SdeNames.Type(type, row.ShipName ?? ""));
        else if (row.ShipName is { Length: > 0 } ship) parts.Add(ship);
        parts.Add(row.Source switch
        {
            EveConsole.Models.IntelLastSeenSource.LocalPaste   => IntelText.PilotSourceLocal,
            EveConsole.Models.IntelLastSeenSource.KillAttacker => IntelText.PilotSourceAttacker,
            EveConsole.Models.IntelLastSeenSource.KillVictim   => IntelText.PilotSourceVictim,
            _                                                  => IntelText.PilotSourceReport,
        });
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }
}
