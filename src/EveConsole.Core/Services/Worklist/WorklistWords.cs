using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>What the Worklist calls a task and the order it reads in, for each of the screens that lists them.</summary>
public static class WorklistWords
{
    /// <summary>What sort of doing it is.</summary>
    public static string Kind(WorklistItem item) => item.Kind switch
    {
        WorklistKind.Buy         => WorklistText.KindBuy,
        // A heading of its own per kind of trip: the loop flown between structures, a run a few
        // gates over and an import from the far side of the map are three different errands.
        WorklistKind.Haul        => item.Lane switch
        {
            HaulLane.InSystem     => WorklistText.KindHaulInSystem,
            HaulLane.Nearby       => WorklistText.KindHaulNearby,
            HaulLane.LongDistance => WorklistText.KindHaulLongDistance,
            _                     => WorklistText.KindHaul,
        },
        WorklistKind.Transfer    => WorklistText.KindTransfer,
        WorklistKind.Refine      => WorklistText.KindRefine,
        WorklistKind.Decompress  => WorklistText.KindDecompress,
        WorklistKind.Job         => WorklistText.KindJob,
        WorklistKind.AssetSafety => WorklistText.KindAssetSafety,
        WorklistKind.SkillQueue  => WorklistText.KindSkillQueue,
        WorklistKind.Pi          => WorklistText.KindPi,
        WorklistKind.Structure   => WorklistText.KindStructure,
        _                        => WorklistText.KindCorpProject,
    };

    /// <summary>Whether it can be done now, and what it waits on when only time is in the way.</summary>
    public static string Readiness(WorklistItem item) => item.Readiness switch
    {
        WorklistReadiness.Ready   => WorklistText.StateReady,
        WorklistReadiness.Blocked => WorklistText.StateBlocked,
        // Named for what it waits on, which is what the summary above the list counts.
        _                         => item.Stop == WorklistStop.NoSlot ? WorklistText.TopNoSlot : WorklistText.StateWaiting,
    };

    /// <summary>A trip's two ends; a loop's first stop, since it has no single far end.</summary>
    public static string Route(WorklistItem item) => item.IsLoop
        ? string.Format(WorklistText.HaulLoopRoute, item.LocationName)
        : $"{item.LocationName}  →  {item.DestinationName}";

    /// <summary>How a haul's lane makes the trip: who flies it, the method and the gates, the ship, and how many loads it comes to. Empty for anything else.</summary>
    public static string HaulPlan(WorklistItem item)
    {
        if (item.Kind != WorklistKind.Haul) return "";

        // Who flies it first: with two pilots sharing a system, which loop is whose is the
        // first thing to know.
        var parts = new List<string>();
        if (item.CharacterName.Length > 0) parts.Add(item.CharacterName);

        if (item.Lane != HaulLane.InSystem)
        {
            parts.Add(HaulLaneText.Method(item.HaulMethod));
            parts.Add(item.HaulJumps > 0 ? string.Format(WorklistText.HaulJumps, item.HaulJumps)
                                          : WorklistText.HaulNoGateRoute);
        }

        // The hold beside the hull: what the trip was sized with, so a plan that looks short of
        // room can be checked against the game at a glance.
        if (item.HaulShipName.Length > 0)
            parts.Add(item.HaulCapacity > 0
                ? string.Format(WorklistText.HaulShipHold, SdeNames.Type(item.HaulShipTypeId, item.HaulShipName), item.HaulCapacity)
                : SdeNames.Type(item.HaulShipTypeId, item.HaulShipName));

        // A loop says how long it is and how often it turns round; its loads are in its stops.
        if (item.IsLoop)
        {
            parts.Add(string.Format(WorklistText.HaulLoopStops, item.Stops.Count));
            if (item.LoopTurns > 0) parts.Add(string.Format(WorklistText.HaulLoopTurns, item.LoopTurns));
        }
        else if (item.HaulCapacity > 0 && item.Volume > 0)
        {
            var loads = (int)Math.Ceiling(item.Volume / item.HaulCapacity);

            // Shared only when there is more than one load to share, and among no more pilots
            // than there are loads: one load is one pilot's trip however many are listed.
            var pilots = Math.Min(item.HaulPilots, loads);
            parts.Add(pilots > 1
                ? string.Format(WorklistText.HaulLoadsShared, loads, pilots,
                                (int)Math.Ceiling(loads / (double)pilots))
                : string.Format(WorklistText.HaulLoads, loads));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>As the list reads: what can be done first, then by what matters most.</summary>
    public static IEnumerable<WorklistItem> InOrder(IEnumerable<WorklistItem> items) =>
        items
            // Blocked last: the list is read top-down looking for something to do, and an
            // item that cannot be actioned does not belong at the top of that read.
            .OrderBy(i => i.Readiness == WorklistReadiness.Blocked ? 1 : 0)
            // ⚠️ The LIVE priority for anything the planner ranked, not the stamped
            // one. Priority is inherited during the demand walk and expires as the
            // work that justified it is planned, so the stamped figure and the figure
            // the planner actually sorted on are different numbers — and sorting on
            // the stamped one produced a list running 50, then 30, then 216, then 80
            // while claiming to be in priority order.
            .ThenByDescending(i => i.PlanSequence == 0 ? i.Priority : i.SortPriority)
            // ⚠️ Plan order, before anything alphabetical. Everything the industry
            // planner raises inherits one priority from the order at the top of its
            // chain, so priority separates none of it and the sort used to fall through
            // to the title — presenting a ranked plan as an alphabetical list.
            .ThenBy(i => i.PlanSequence == 0 ? int.MaxValue : i.PlanSequence)
            // ⚠️ Below priority, never folded into it. A haul that restarts four
            // jobs beats one that restarts one, but neither may jump the order band,
            // where a single step means a whole customer order.
            .ThenByDescending(i => i.Unblocks)
            .ThenBy(i => i.CharacterName)
            .ThenBy(i => i.Title);
}
