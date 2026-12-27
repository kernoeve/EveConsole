using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Intel;

namespace EveConsole.Companion;

/// <summary>Who was reported or killed near the characters that are logged in: by system, the gate camps, and line by line.</summary>
public sealed class IntelScreen(IntelSnapshotService intel, IntelDistanceService distances) : ICompanionScreen
{
    /// <summary>As the desktop's tool starts out.</summary>
    private const int Reach = 15;
    private const int Most = 100;
    private const string Board = "board", Camps = "camps", Feed = "feed";

    public string Id   => "intel";
    public string Name => ShellText.NavIntel;
    public string Icon => "eye";
    public string Heading => ShellText.NavGroupStructures;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var intelNow = await intel.FreshAsync(TimeSpan.FromSeconds(ask.Fresh ? 2 : 10), ct).ConfigureAwait(false);
        var now      = AppClock.UtcNow;
        var show     = ask.Show is Camps or Feed ? ask.Show : Board;
        var viewer   = new IntelViewer { Origins = [.. intelNow.Own.Select(o => new IntelOrigin(o.CharacterId, o.SystemId))], MaxJumps = Reach, SystemCap = Most, FeedCap = Most };

        var isAlone = intelNow.Own.Count == 0;
        var screen  = new ScreenReply(now, [], Show: show, Find: "here", AskAgain: 15,
            Choices: [new(Board, IntelText.TabBoard), new(Camps, IntelText.TabCamps), new(Feed, IntelText.TabFeed)],
            Note: Say.Lines(isAlone ? PhoneText.IntelEverywhere : string.Format(PhoneText.IntelReach, Reach), intelNow.Channels.Count == 0 ? IntelText.PanelNoChannels : null),
            Empty: show == Camps ? IntelText.CampsEmpty : PhoneText.IntelNone);
        if (show == Camps) return Say.Listed(screen, IntelLens.ProjectCamps(intelNow, viewer, distances, now), c => Camp(c, intelNow, now));

        var view = IntelLens.Project(intelNow, viewer, distances, now);
        return show == Feed
            ? Say.Listed(screen, view.Feed, e => IntelRows.Event(e, intelNow, now, true))
            : Say.Listed(screen, view.Systems, s => IntelRows.System(s, view, intelNow, now, true));
    }

    private static ScreenRow Camp(IntelCampRow c, IntelSnapshot intelNow, DateTimeOffset now)
    {
        var gate  = c.Camp is { } camp ? intelNow.SystemName(camp.GateSystemId) : c.ReportedGate;
        var sizes = c.Camp is null ? null : Say.Dots(
            Plurals.Format(IntelText.ResourceManager, nameof(IntelText.CampKillsOther), c.Camp.KillMailIds.Count),
            Plurals.Format(IntelText.ResourceManager, nameof(IntelText.CampAttackersOther), c.Camp.Attackers.Count));
        return new(intelNow.SystemName(c.SystemId), Say.Lines(string.IsNullOrEmpty(gate) ? null : string.Format(IntelText.CampGate, gate), sizes, IntelWords.Flags(0, c.Camp)),
            IntelRows.Jumps(c.Jumps), Say.Dots(c.Active ? IntelText.CampStateActive : IntelText.CampStateEnded, IntelWords.Age(c.LastAt, now)),
            Tone: c.Active ? "bad" : "dim", Opens: MapScreen.Page(c.SystemId));
    }
}

/// <summary>A system's intel in rows, for every screen that shows any.</summary>
internal static class IntelRows
{
    private const int MostGroups = 3, MostPilots = 40, MostEvents = 20;

    public static string? Jumps(int? jumps) => jumps is { } j ? string.Format(IntelText.RangeShort, j) : null;

    /// <param name="withMap">With a way to all else there is about the system.</param>
    public static ScreenRow System(IntelSystemRow s, IntelView view, IntelSnapshot intel, DateTimeOffset now, bool withMap)
    {
        var there = IntelHostiles.Of(s, intel, now, view.KillsShown);
        var hulls = string.Join(", ", there.Hulls.Take(MostGroups).Select(h => h.Count > 1 ? string.Format(IntelText.HullTimes, h.Name, h.Count) : h.Name));
        var flags = IntelWords.Flags(s.Facts.Aggregate(0, (f, x) => f | (int)x.Flag), s.Camps is [var camp, ..] ? camp : null);
        var state = s.State switch { IntelSystemState.Clear => IntelText.BoardClear, IntelSystemState.NoVisual => IntelText.BoardNoVisual, _ => null };
        return new(intel.SystemName(s.SystemId), Say.Lines(Who(there), hulls, Say.Dots(state, flags, there.Kills > 0 ? $"{IntelText.ColKills}: {there.Kills:N0}" : null)),
            Jumps(s.Jumps), IntelWords.Age(s.NewestAt, now), Tone: Tone(s), Picture: there.Single is { } one ? Say.Portrait(one.CharacterId) : null,
            Id: s.SystemId.ToString(CultureInfo.InvariantCulture), More: Inside(s, there, view, intel, now, withMap));
    }

    private static string Tone(IntelSystemRow s) => s.State == IntelSystemState.Clear ? "good" : s.Tier is StandingTier.Red or StandingTier.Orange || s.Camps.Count > 0 ? "bad" : "warn";

    /// <summary>One pilot by name, more of them by whom they fly for.</summary>
    private static string? Who(IntelSystemHostiles there)
    {
        if (there.Single is { } one) return Say.Dots(PilotName(one.CharacterId, one.Name), there.Groups is [var only] ? GroupName(only) : null);
        var names = there.Groups.Count > 0
            ? there.Groups.Take(MostGroups).Select(g => string.Format(IntelText.HullTimes, GroupName(g), g.Count))
            : there.Pilots.Take(MostGroups).Select(p => PilotName(p.CharacterId, p.Name));
        var text = string.Join(", ", names);
        return there.Unnamed == 0 ? text : Say.Dots(text, string.Format(IntelText.PlusUnnamed, there.Unnamed));
    }

    private static string PilotName(long id, string? name) => name is { Length: > 0 } ? name : id.ToString(CultureInfo.InvariantCulture);
    private static string GroupName(IntelWhoGroup g) => g.Name ?? string.Format(g.Kind == IntelWhoKind.Alliance ? MapText.AllianceNumbered : MapText.CorporationNumbered, g.Id);

    private static List<ScreenSection> Inside(IntelSystemRow s, IntelSystemHostiles there, IntelView view, IntelSnapshot intel, DateTimeOffset now, bool withMap)
    {
        var from = s.NearestOrigin is { } id ? intel.Own.FirstOrDefault(o => o.CharacterId == id)?.Name : null;
        ScreenRow Pilot(IntelHostile p) => new(PilotName(p.CharacterId, p.Name), Say.Lines(p.Ship, Say.Dots(intel.EntityName(p.CorporationId), intel.EntityName(p.AllianceId))),
            IntelWords.Age(p.SeenAt, now), Say.Dots(p.OnKill ? IntelText.PilotSourceAttacker : null, p.NoVisual ? IntelText.PilotNoVisual : null),
            Tone: p.Tier is StandingTier.Red or StandingTier.Orange ? "bad" : null, Picture: Say.Portrait(p.CharacterId), Opens: PeopleScreen.Pilot(p.CharacterId));
        return [.. Say.Filled(
        [
            Say.Facts("", (MapText.Region, intel.RegionName(s.SystemId)), (IntelText.ColNearest, IntelWords.JumpsTip(s.Jumps, s.ViaWormhole, from)),
                (IntelText.ColMoving, s.HeadingSystemId is { } to ? string.Format(IntelText.HeadingTo, intel.SystemName(to)) : null)),
            withMap ? new("", [new(PhoneText.MapAboutSystem, Opens: MapScreen.Page(s.SystemId))]) : null,
            new(IntelText.SectionPilots, [.. there.Pilots.Take(MostPilots).Select(Pilot)]),
            new(IntelText.SectionEvents, [.. view.Feed.Where(e => e.Event.SystemId == s.SystemId).Take(MostEvents).SelectMany(e => e.FollowUps.Prepend(e)).Select(e => Event(e, intel, now, false))]),
        ])];
    }

    /// <param name="named">Under the name of its system, in a list of many of them.</param>
    public static ScreenRow Event(IntelFeedRow row, IntelSnapshot intel, DateTimeOffset now, bool named)
    {
        var e    = row.Event;
        var kind = e.Kind switch
        {
            IntelEventKind.FollowUp   => IntelText.KindFollowUp,
            IntelEventKind.Clear      => IntelText.KindClear,
            IntelEventKind.LocalPaste => IntelText.KindLocalPaste,
            IntelEventKind.Dscan      => IntelText.KindDscan,
            IntelEventKind.Kill       => IntelText.KindKill,
            IntelEventKind.CampFormed => IntelText.KindCamp,
            _                         => IntelText.KindReport,
        };
        var gate = e.NearGate is { } near ? string.Format(IntelText.NearGate, intel.SystemName(near.DestinationSystemId)) : null;
        var said = e.Kind switch
        {
            IntelEventKind.Kill => Say.Lines(Say.Dots(e.VictimName ?? intel.EntityName(e.VictimId), e.VictimShip), gate),
            IntelEventKind.CampFormed => gate,
            // What was written, where something was; else what was made of it.
            _ => e.Message is { Length: > 0 } words ? words : Say.Lines(string.Join(", ", row.Pilots.Select(p => PilotName(p.Pilot.CharacterId, p.Pilot.Name))), Say.Dots(e.Ships, IntelWords.Flags(e.Flags))),
        };
        var who = e.Reporter is { Length: > 0 } reporter ? Say.Dots(reporter, e.Channel is { Length: > 0 } channel ? intel.ChannelLabel(channel) : null) : null;
        return new(named ? intel.SystemName(e.SystemId) : kind, Say.Lines(named ? kind : null, said, who), named ? Jumps(row.Jumps) : null, IntelWords.Age(e.At, now),
            Tone: row.Expired ? "dim" : e.Kind == IntelEventKind.Clear ? "good" : null, Picture: e is { Kind: IntelEventKind.Kill, VictimShipTypeId: > 0 } ? Say.Type(e.VictimShipTypeId) : null,
            Opens: e is { Kind: IntelEventKind.Kill, KillMailId: { } kill } ? string.Create(CultureInfo.InvariantCulture, $"killmails/{kill}") : named ? MapScreen.Page(e.SystemId) : null);
    }
}
