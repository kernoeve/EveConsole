using EveConsole.Localization;
using EveConsole.Services.Pi;

namespace EveConsole.Services.Worklist;

/// <summary>
/// Planetary Industry work: the systems to visit now and what to do on each planet there, colonies to
/// set up, and command centers to upgrade.
///
/// <para>Only characters that do PI (<see cref="PiCharacters"/>): <see cref="PiService"/> returns
/// no one else, so a character whose PI box is cleared raises nothing here. The lead times are the
/// ones the Overview alerts use (Settings → Industry), so a colony the alerts call "stopping" is
/// the colony this asks to have restarted. The alerts' own switches do not silence these: the
/// worklist has its own switch per source, and a task list that hides work because a banner was
/// turned off would be wrong in a way nobody could see.</para>
///
/// <para>The rules themselves are <see cref="PiTaskPlanner"/>, a pure function of the colonies, so
/// tools/PiEngineCheck can run them on constructed data.</para>
/// </summary>
public class PiGenerator(PiVisitService visits) : IWorklistGenerator
{
    public const string SourceId = "planetary_industry";

    public string Id          => SourceId;
    public string DisplayName => WorklistText.SourcePlanetaryIndustry;

    public async Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default)
    {
        var due        = await visits.DueAsync(ct).ConfigureAwait(false);
        var characters = await visits.Pi.CharactersAsync(ct).ConfigureAwait(false);
        if (due.Visits.Count == 0 && characters.Count == 0) return [];

        var names = await visits.Pi.TypeNamesAsync(
            due.Visits.SelectMany(v => v.Planets).SelectMany(p => p.TakeOff.Keys.Concat(p.Bring.Items.Select(i => i.TypeId))), ct).ConfigureAwait(false);

        return PiTaskPlanner.Plan(due, characters, names);
    }
}

/// <summary>
/// The tasks for what <see cref="PiVisitPlanner"/> says is due: one for each character and system,
/// with a line for each planet there. Pure, so tools/PiEngineCheck runs it on constructed data.
///
/// <para><b>Priorities</b>, against <see cref="WorklistPriority"/>:</para>
/// <list type="bullet">
/// <item>A visit with a stopped extractor or a factory planet out of input is <see cref="WorklistPriority.Missing"/>:
/// something that should be running is not, and every hour of it is output that never exists. One
/// only to restart extractors that have not stopped yet keeps the same priority and says
/// <see cref="WorklistReadiness.Waiting"/> instead.</item>
/// <item>A visit only to take output off is <see cref="WorklistPriority.HaulUnblocking"/>: a full
/// store throws away each cycle's output, which is exactly a haul that something is waiting on.</item>
/// <item>Setting up a colony and upgrading a command center are <see cref="WorklistPriority.Housekeeping"/>:
/// real, worth doing, and costing nothing by waiting a day.</item>
/// </list>
///
/// <para><b>Keys</b> name the character and the system (or planet) and the kind of task — never a
/// quantity or a time, so a task keeps its age and its snooze as the estimates move. A visit was
/// three kinds of task once; it takes over what was snoozed of them (<see cref="WorklistItem.FormerKeys"/>).</para>
/// </summary>
public static class PiTaskPlanner
{
    public static List<WorklistItem> Plan(PiDueWork due, IReadOnlyList<PiCharacterStatus> characters, IReadOnlyDictionary<int, string> typeNames)
    {
        var items = due.Visits.Select(v => Visit(v, due, typeNames)).ToList();

        // ── Set up a colony, upgrade a command center — from the colony list ───────
        foreach (var ch in characters.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (ch.ColoniesFree > 0)
                items.Add(new WorklistItem
                {
                    Key           = $"pi:setup:{ch.CharacterId}",
                    Source        = PiGenerator.SourceId,
                    Kind          = WorklistKind.Pi,
                    Title         = Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.PiSetUpTitleOther), ch.ColoniesFree),
                    Detail        = string.Format(WorklistText.PiSetUpDetail, ch.ColoniesUsed, ch.ColoniesAllowed),
                    Readiness     = WorklistReadiness.Ready,
                    CharacterId   = ch.CharacterId,
                    CharacterName = ch.Name,
                    Priority      = WorklistPriority.Housekeeping,
                    // Whose slots: the character is the whole of the task.
                    IconUrl       = WorklistIcons.Portrait(ch.CharacterId),
                });

            foreach (var slot in ch.Colonies.Where(s => s.UpgradeHeadroom > 0))
            {
                var planet = PiNames.Planet(slot.PlanetId, slot.PlanetName, slot.SolarSystemId, slot.SystemName);
                items.Add(new WorklistItem
                {
                    Key           = $"pi:upgrade:{ch.CharacterId}:{slot.PlanetId}",
                    Source        = PiGenerator.SourceId,
                    Kind          = WorklistKind.Pi,
                    Title         = string.Format(WorklistText.PiUpgradeTitle, planet, slot.MaxUpgradeLevel),
                    Detail        = string.Format(WorklistText.PiUpgradeDetail, slot.UpgradeLevel, slot.MaxUpgradeLevel),
                    Readiness     = WorklistReadiness.Ready,
                    CharacterId   = ch.CharacterId,
                    CharacterName = ch.Name,
                    LocationId    = slot.PlanetId,
                    LocationName  = planet,
                    Priority      = WorklistPriority.Housekeeping,
                    IconUrl       = PlanetTypeIds.GetValueOrDefault(slot.PlanetType.ToLowerInvariant()) is int pt and > 0 ? WorklistIcons.Type(pt) : null,
                });
            }
        }

        return items;
    }

    private static WorklistItem Visit(PiSystemVisit v, PiDueWork due, IReadOnlyDictionary<int, string> typeNames)
    {
        string Name(int typeId) => PiNames.Type(typeId, typeNames.GetValueOrDefault(typeId));
        List<WorklistLine> Lines(IEnumerable<(int TypeId, long Units)> goods, Func<int, string> place) => goods
            .Select(g => new WorklistLine(g.TypeId, Name(g.TypeId), g.Units) { Place = place(g.TypeId) })
            .OrderBy(l => l.TypeName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var planets = v.Planets.Select(p => new WorklistPlanet(p.Colony.PlanetId, PiNames.Planet(p.Colony), WhatToDo(p),
                Lines(p.TakeOff.Select(kv => (kv.Key, kv.Value)), _ => ""),
                Lines(p.Bring.Items.Select(i => (i.TypeId, i.Quantity)), t => Have(t, due))))
            .ToList();
        var all = planets.SelectMany(p => p.TakeOff.Concat(p.Bring))
            .GroupBy(l => l.TypeId)
            .Select(g => new WorklistLine(g.Key, g.First().TypeName, g.Sum(l => l.Quantity)))
            .OrderBy(l => l.TypeName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var first   = v.Planets[0];
        var system  = PiNames.System(v.SolarSystemId, v.SystemName);
        var single  = v.Planets.Count == 1;
        // Nothing to do yet but wait for the extractors: everything else can be done now.
        var waiting = v.Reason == PiVisitReason.ExtractorsStopping;
        var stops   = v.Planets.Where(p => p.Attention.ExtractorsStopping).Min(p => p.Attention.ExtractorsStopAt - p.Attention.Now);

        return new WorklistItem
        {
            Key           = $"pi:visit:{v.CharacterId}:{v.SolarSystemId}",
            FormerKeys    = FormerKeys(v),
            Source        = PiGenerator.SourceId,
            Kind          = WorklistKind.Pi,
            Title         = Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.PiVisitTitleOther), v.Planets.Count,
                                           single ? PiNames.Planet(first.Colony) : system, ReasonText(v.Reason)),
            Detail        = string.Join(" ", planets.Select(p => $"{p.Name}: {p.WhatToDo}")),
            Readiness     = waiting ? WorklistReadiness.Waiting : WorklistReadiness.Ready,
            BlockedBy     = waiting ? string.Format(WorklistText.PiRestartWaiting, PiFormat.Duration(stops ?? TimeSpan.Zero)) : "",
            CharacterId   = v.CharacterId,
            CharacterName = v.CharacterName,
            // Where the stop is: the planet itself, or the system for several.
            LocationId    = single ? first.Colony.PlanetId : v.SolarSystemId,
            LocationName  = single ? PiNames.Planet(first.Colony) : system,
            Planets       = planets,
            Lines         = all,
            TypeId        = all.Count > 0 ? all[0].TypeId : 0,
            TypeName      = all.Count > 0 ? all[0].TypeName : "",
            Priority      = v.Reason is PiVisitReason.StorageFull or PiVisitReason.StorageFilling
                                ? WorklistPriority.HaulUnblocking : WorklistPriority.Missing,
            DataAsOf      = v.Planets.Min(p => p.Colony.Forecast.SnapshotAt),
            // With nothing to carry, the planet it is about: its own SDE type, the barren rock or the gas giant.
            IconUrl       = all.Count == 0 && first.Colony.PlanetTypeId > 0 ? WorklistIcons.Type(first.Colony.PlanetTypeId) : null,
        };
    }

    private static string ReasonText(PiVisitReason reason) => reason switch
    {
        PiVisitReason.ExtractorsStopped  => WorklistText.PiReasonExtractorsStopped,
        PiVisitReason.InputsOut          => WorklistText.PiReasonInputsOut,
        PiVisitReason.StorageFull        => WorklistText.PiReasonStorageFull,
        PiVisitReason.InputsLow          => WorklistText.PiReasonInputsLow,
        PiVisitReason.StorageFilling     => WorklistText.PiReasonStorageFilling,
        _                                => WorklistText.PiReasonExtractorsStopping,
    };

    /// <summary>One planet's work in sentences: what, and why now.</summary>
    private static string WhatToDo(PiColonyVisit p)
    {
        var a   = p.Attention;
        var say = new List<string>();
        if (p.Restart && a.ExtractorsStopAt is { } stop)
            say.Add(stop <= a.Now
                ? string.Format(WorklistText.PiVisitRestartStopped, PiFormat.Duration(a.Now - stop), PiFormat.When(stop))
                : string.Format(WorklistText.PiVisitRestartStopping, PiFormat.Duration(stop - a.Now), PiFormat.When(stop)));
        if (p.TakeOff.Count > 0)
            say.Add(a.StorageFull    ? WorklistText.PiVisitTakeOffFull
                  : a.StorageFilling ? string.Format(WorklistText.PiVisitTakeOffFilling, PiFormat.Duration(a.StorageFullAt!.Value - a.Now))
                  :                    WorklistText.PiVisitTakeOffCollect);
        if ((p.Bring.Items.Count > 0 || p.Bring.NoRoom) && a.InputsRunOutAt is { } empty)
        {
            say.Add(string.Format(a.InputsOut ? WorklistText.PiVisitBringOut : WorklistText.PiVisitBringLow, PiFormat.Duration(empty - a.Now)));
            say.Add(p.Bring.NoRoom  ? WorklistText.PiVisitNoRoom
                  : p.Bring.Limited ? string.Format(WorklistText.PiVisitBringLimited, p.Bring.Covers.ToString("0.#"), p.Bring.Days.ToString("0.#"))
                  :                   Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.PiVisitBringLastsOther), (long)p.Bring.Days));
        }
        return string.Join(" ", say);
    }

    /// <summary>What there is of an input already, and where: the place with the most, what is in
    /// other places, and what waits on the player's colonies.</summary>
    private static string Have(int typeId, PiDueWork due)
    {
        var parts = new List<string>();
        var piles = due.Stock.Where(s => s.TypeId == typeId).ToList();
        if (piles.Count > 0)
        {
            var most = piles[0];
            var rest = piles.Skip(1).Sum(p => p.Units);
            parts.Add(rest > 0 ? string.Format(WorklistText.PiVisitHaveMore, most.Units, most.Place, rest)
                               : string.Format(WorklistText.PiVisitHave, most.Units, most.Place));
        }
        if (due.Supply.FirstOrDefault(s => s.TypeId == typeId) is { OnColonies: > 0 } supply)
            parts.Add(string.Format(WorklistText.PiVisitOnColonies, supply.OnColonies));
        return parts.Count > 0 ? string.Join(CommonText.ListSeparator, parts) : WorklistText.PiVisitNoneOwned;
    }

    /// <summary>The tasks this one replaced, for whatever of them would be due now.</summary>
    private static List<string> FormerKeys(PiSystemVisit v)
    {
        var keys = v.Planets.Where(p => p.Restart).Select(p => $"pi:extractors:{v.CharacterId}:{p.Colony.PlanetId}")
            .Concat(v.Planets.Where(p => p.Bring.Items.Count > 0).Select(p => $"pi:haul_in:{v.CharacterId}:{p.Colony.PlanetId}"))
            .ToList();
        if (v.Planets.Any(p => p.TakeOff.Count > 0)) keys.Add($"pi:haul_out:{v.CharacterId}:{v.SolarSystemId}");
        return keys;
    }

    /// <summary>
    /// The planet types by ESI's word for them, for a colony slot, which knows only the word. The
    /// SDE's own type ids ("Planet (Barren)" and so on); the colony's own type is used where known.
    /// </summary>
    private static readonly Dictionary<string, int> PlanetTypeIds = new()
    {
        ["temperate"] = 11, ["ice"] = 12, ["gas"] = 13, ["oceanic"] = 2014,
        ["lava"] = 2015, ["barren"] = 2016, ["storm"] = 2017, ["plasma"] = 2063,
    };
}
