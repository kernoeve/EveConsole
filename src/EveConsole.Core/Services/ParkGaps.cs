namespace EveConsole.Services;

public enum ParkGapKind { NoSystem, NoServices, StillNpc, EmptyRigs, NotLinked, NoTax }

/// <summary>Something not filled in on a park's structure. <paramref name="MustFix"/>: costs or jobs are wrong without it; otherwise it can be right as it is.</summary>
public readonly record struct ParkGap(ParkGapKind Kind, bool MustFix);

/// <summary>What of a structure decides its gaps. <paramref name="HasSystem"/> is whether its system is one the costs can find.</summary>
public sealed record StructureFacts(string TypeKey, bool HasSystem, int Services, int EmptyRigs, long? LinkedId, string Name, decimal Tax);

/// <summary>What is missing on a structure of an indy park. A hint only: nothing is blocked by it.</summary>
public static class ParkGaps
{
    /// <param name="hullNames">What a player structure's hull may be called, in English and in the interface language: a name
    /// with one in it is a player structure's.</param>
    public static IReadOnlyList<ParkGap> Of(StructureFacts s, IEnumerable<string> hullNames)
    {
        var npc  = s.TypeKey == IndyParkStore.NpcStationKey;
        var gaps = new List<ParkGap>();
        if (!s.HasSystem) gaps.Add(new(ParkGapKind.NoSystem, true));
        if (NoServices(s.TypeKey, s.Services)) gaps.Add(new(ParkGapKind.NoServices, true));

        // An NPC station's id is an int; anything above is a player structure's.
        if (npc && (s.LinkedId > int.MaxValue || hullNames.Any(h => h.Length > 0 && s.Name.Contains(h, StringComparison.CurrentCultureIgnoreCase))))
            gaps.Add(new(ParkGapKind.StillNpc, false));
        if (!npc && s.EmptyRigs > 0) gaps.Add(new(ParkGapKind.EmptyRigs, false));
        if (s.LinkedId is null) gaps.Add(new(ParkGapKind.NotLinked, false));
        if (!npc && s.Tax == 0) gaps.Add(new(ParkGapKind.NoTax, false));
        return gaps;
    }

    /// <summary>A player structure with no service module runs no job. An NPC station's services are its own.</summary>
    internal static bool NoServices(string typeKey, int services) => typeKey != IndyParkStore.NpcStationKey && services == 0;
}
