using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>How a skyhook that can be raided is said and marked, on the map and on a system's page.</summary>
public static class SkyhookText
{
    /// <summary>Most skyhooks listed in one hover. The rest are counted.</summary>
    private const int MaxListed = 20;

    /// <summary>"Planet I: open, 1 h 05 m left (EVE 09:13)" or "Planet I: opens in 32 m (EVE 10:05 to 12:05)".</summary>
    public static string Line(RaidableSkyhook s, DateTimeOffset now)
    {
        var planet = s.PlanetName.Length > 0 ? s.PlanetName : string.Format(MapText.SkyhookPlanetId, s.PlanetId);
        return s.IsOpen(now)
            ? string.Format(CultureInfo.CurrentCulture, MapText.SkyhookOpen, planet, CampaignText.Span(s.End - now), s.End.UtcDateTime)
            : string.Format(CultureInfo.CurrentCulture, MapText.SkyhookSoon, planet, CampaignText.Span(s.Start - now), s.Start.UtcDateTime, s.End.UtcDateTime);
    }

    /// <summary>How many are open and to come, and when the list was read.</summary>
    public static string Summary(RaidableSkyhookList list, DateTimeOffset now)
    {
        if (list.ReadAt is not { } read) return "";
        var open = list.Current(now).Count(s => s.IsOpen(now));
        return string.Format(CultureInfo.CurrentCulture, MapText.SkyhookSummary, open, list.Current(now).Count() - open, read.UtcDateTime);
    }

    /// <summary>Said on the map while the list can't be read; "" while it can.</summary>
    public static string Warning(RaidableSkyhookList list, DateTimeOffset now) =>
        !list.Failed ? ""
        : list.ReadAt is { } read ? string.Format(CultureInfo.CurrentCulture, MapText.SkyhookStale, CampaignText.Span(now - read))
        : MapText.SkyhookUnread;

    /// <summary>A mark on each system with a skyhook open or to come, and on each region holding any, for the zoomed-out tier.</summary>
    internal static Dictionary<int, MapSkyhookMark> Marks(RaidableSkyhookList list, MapGraph graph, DateTimeOffset now)
    {
        var marks   = new Dictionary<int, MapSkyhookMark>();
        var current = list.Current(now).ToList();
        if (current.Count == 0) return marks;
        var nodes   = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        var regions = graph.Nodes.Where(n => n.IsRegion && graph.IsContinuous).GroupBy(n => n.RegionId).ToDictionary(g => g.Key, g => g.First());

        foreach (var g in current.GroupBy(s => s.SystemId))
            if (nodes.TryGetValue(g.Key, out var node))
                marks[g.Key] = Mark(node.Label, [.. g], now);

        // The planet's name starts with the system's, so a region's lines need no system in front.
        foreach (var g in current.GroupBy(s => s.RegionId))
            if (regions.TryGetValue(g.Key, out var region))
                marks[region.Id] = Mark(region.Label, [.. g], now);
        return marks;
    }

    private static MapSkyhookMark Mark(string place, List<RaidableSkyhook> all, DateTimeOffset now)
    {
        var lines = all.OrderByDescending(s => s.IsOpen(now)).ThenBy(s => s.IsOpen(now) ? s.End : s.Start).Take(MaxListed).Select(s => Line(s, now)).ToList();
        if (all.Count > MaxListed) lines.Add(string.Format(MapText.SkyhookMore, all.Count - MaxListed));
        return new MapSkyhookMark(string.Format(MapText.SkyhookTitle, place), string.Join("\n", lines), all.Count, all.Any(s => s.IsOpen(now)));
    }
}
