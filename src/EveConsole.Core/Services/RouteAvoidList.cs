using System.Globalization;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What an entry of the avoid list is. The game's ids say it: each kind has a range of its own.</summary>
public enum AvoidKind { System, Constellation, Region, AllowedSystem }

/// <summary>
/// Where routes keep out of, read for one plan: systems, whole constellations and regions, and the systems inside those that are
/// allowed all the same. An entry is the thing's own id, below zero for an allowed system.
/// </summary>
public sealed class AvoidRules(IEnumerable<int> entries)
{
    private readonly HashSet<int> _entries = [.. entries];

    public static AvoidKind KindOf(int entry) =>
        entry < 0 ? AvoidKind.AllowedSystem : entry >= 30_000_000 ? AvoidKind.System : entry >= 20_000_000 ? AvoidKind.Constellation : AvoidKind.Region;

    public bool IsAlone(int systemId) => _entries.Contains(systemId);

    /// <summary>The constellation or region on the list that keeps a system off a route; 0 when none does.</summary>
    public int AreaOf(int systemId, int constellationId, int regionId) =>
        _entries.Contains(-systemId) ? 0 : _entries.Contains(constellationId) ? constellationId : _entries.Contains(regionId) ? regionId : 0;
}

/// <summary>
/// Where routes keep out of: kept on this machine (UiState), like the rest of a pilot's
/// planning preferences, and shared by everything that edits it — the route planner's list, and
/// the right-click on a system on the map or in a route. A constellation or a region is kept as itself, so it is one line and comes
/// off in one go.
/// </summary>
public static class RouteAvoidList
{
    private static HashSet<int>? _entries;
    private static HashSet<int>? _systems;
    // Which constellation and region each system is in. Empty until read: until then only the systems listed themselves are known.
    private static IReadOnlyDictionary<int, (int Constellation, int Region)> _places = new Dictionary<int, (int, int)>();
    private static readonly object Gate = new();

    /// <summary>Raised after the list changed, from whichever thread changed it.</summary>
    public static event Action? Changed;

    /// <summary>Reads which constellation and region each system is in. Done by the first tool that plans or draws a map.</summary>
    public static async Task ReadPlacesAsync(IDbContextFactory<AppDbContext> dbFactory, CancellationToken ct = default)
    {
        lock (Gate) if (_places.Count > 0) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var places = await db.SdeSolarSystems.AsNoTracking().Select(s => new { s.SolarSystemId, s.ConstellationId, s.RegionId })
            .ToDictionaryAsync(s => s.SolarSystemId, s => (s.ConstellationId, s.RegionId), ct).ConfigureAwait(false);
        bool hasAreas;
        lock (Gate)
        {
            (_places, _systems) = (places, null);
            hasAreas = Load().Any(e => AvoidRules.KindOf(e) is AvoidKind.Constellation or AvoidKind.Region);
        }
        if (hasAreas) Changed?.Invoke();
    }

    private static HashSet<int> Load()
    {
        if (_entries is { } entries) return entries;
        var text = UiState.Get(UiState.RouteAvoid) ?? "";
        _entries = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                       .Select(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0)
                       .Where(id => id != 0)
                       .ToHashSet();
        return _entries;
    }

    private static HashSet<int> Systems()
    {
        if (_systems is { } ready) return ready;
        var entries = Load();
        var rules   = new AvoidRules(entries);
        _systems = [.. entries.Where(e => AvoidRules.KindOf(e) == AvoidKind.System),
                    .. _places.Where(p => rules.AreaOf(p.Key, p.Value.Constellation, p.Value.Region) != 0).Select(p => p.Key)];
        return _systems;
    }

    /// <summary>What is on the list, as <see cref="AvoidRules"/> reads it: what a route is planned with.</summary>
    public static IReadOnlyCollection<int> Entries
    {
        get { lock (Gate) return [.. Load()]; }
    }

    /// <summary>Every system kept out of, those of a constellation or region included.</summary>
    public static IReadOnlyCollection<int> Ids
    {
        get { lock (Gate) return [.. Systems()]; }
    }

    /// <summary>Whether routes keep out of a system, by itself or by where it is.</summary>
    public static bool Contains(int systemId)
    {
        lock (Gate) return Systems().Contains(systemId);
    }

    /// <summary>Whether a constellation or region is on the list as itself.</summary>
    public static bool HasArea(int areaId)
    {
        lock (Gate) return Load().Contains(areaId);
    }

    /// <summary>Puts a system, a constellation or a region on the list.</summary>
    public static void Add(int id) => Change(entries => entries.Remove(-id) | entries.Add(id));

    /// <summary>Takes an entry off, as <see cref="Entries"/> gives it.</summary>
    public static void Remove(int entry) => Change(entries =>
    {
        if (!entries.Remove(entry)) return false;
        // A system allowed inside an area that is no longer avoided needs no saying.
        if (_places.Count > 0)
            entries.RemoveWhere(e => e < 0 && !(_places.TryGetValue(-e, out var p) && (entries.Contains(p.Constellation) || entries.Contains(p.Region))));
        return true;
    });

    /// <summary>Routes keep out of a system if they didn't, and may use it if they did: a system inside an avoided area is then
    /// allowed by itself, and the area stays on the list.</summary>
    public static void Toggle(int systemId) => Change(entries =>
    {
        if (!Systems().Contains(systemId)) { if (!entries.Remove(-systemId)) entries.Add(systemId); return true; }
        entries.Remove(systemId);
        if (_places.TryGetValue(systemId, out var p) && (entries.Contains(p.Constellation) || entries.Contains(p.Region))) entries.Add(-systemId);
        return true;
    });

    private static void Change(Func<HashSet<int>, bool> edit)
    {
        lock (Gate)
        {
            var entries = Load();
            if (!edit(entries)) return;
            _systems = null;
            UiState.Set(UiState.RouteAvoid, string.Join(",", entries.Order().Select(i => i.ToString(CultureInfo.InvariantCulture))));
        }
        Changed?.Invoke();
    }
}
