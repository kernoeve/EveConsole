using System.Collections.Concurrent;
using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Worklist;

namespace EveConsole.Companion;

/// <summary>
/// The Worklist: what to do next, why, and what it takes. A task can be put off, and a haul ticked off.
///
/// <para>⚠️ Building the list is seconds of hard work for the PC, so a phone is shown the last one there is, the desktop's own included,
/// and told to ask again while a newer one is made.</para>
/// </summary>
public sealed class WorklistScreen(WorklistService worklist, AppErrorLogger errors) : ICompanionScreen
{
    private static readonly TimeSpan GoodFor = TimeSpan.FromMinutes(10), FreshFor = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private Task? _building;
    /// <summary>What was ticked off, and when: in a list from before that, it still stands as something to do.</summary>
    private readonly ConcurrentDictionary<(string Task, int Part), DateTimeOffset> _ticked = [];

    public string Id   => "worklist";
    public string Name => ShellText.NavWorklist;
    public string Icon => "checklist";
    public string Heading => ShellText.NavGroupGeneral;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var run = worklist.Latest;
        if (run is null || AppClock.UtcNow - run.GeneratedAt > (ask.Fresh ? FreshFor : GoodFor)) Build();
        // The first one is worth a moment's wait, if it comes in one.
        if (run is null && Building is { } first)
        {
            await Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(20), ct)).ConfigureAwait(false);
            run = worklist.Latest;
        }
        if (run is null) return new(AppClock.UtcNow, [], Empty: Building is null ? PhoneText.WorkFailed : PhoneText.WorkBuilding, MoreSoon: Building is not null);

        var items   = WorklistWords.InOrder(run.AllItems.Where(i => !IsDone(run, i))).ToList();
        var snoozed = items.Where(i => i.IsSnoozed).ToList();
        var ready   = items.Where(i => !i.IsSnoozed && i.Readiness == WorklistReadiness.Ready).ToList();
        var waiting = items.Where(i => !i.IsSnoozed && i.Readiness == WorklistReadiness.Waiting).ToList();
        var blocked = items.Where(i => !i.IsSnoozed && i.Readiness == WorklistReadiness.Blocked).ToList();
        var (show, chosen) = ask.Show switch { "waiting" => ("waiting", waiting), "blocked" => ("blocked", blocked), "snoozed" => ("snoozed", snoozed), _ => ("ready", ready) };

        return Say.Listed(new(run.GeneratedAt, [], Show: show, Find: "here", Empty: PhoneText.WorkNone, MoreSoon: Building is not null,
            Choices:
            [
                new("ready", Say.Count(WorklistText.StateReady, ready.Count)), new("waiting", Say.Count(WorklistText.StateWaiting, waiting.Count)),
                new("blocked", Say.Count(WorklistText.StateBlocked, blocked.Count)), new("snoozed", Say.Count(PhoneText.WorkSetAside, snoozed.Count)),
            ]), chosen, i => Row(run, i));
    }

    // ── One task ─────────────────────────────────────────────────────────────

    private ScreenRow Row(WorklistRun run, WorklistItem i)
    {
        var haul = i.Kind == WorklistKind.Haul;
        return new(haul ? WorklistWords.Route(i) : i.Title,
            Say.Lines(haul ? WorklistWords.HaulPlan(i) : Say.Dots(WorklistWords.Kind(i), i.CharacterName, i.LocationName),
                      i.BlockedBy.Length > 0 ? i.BlockedBy : null,
                      i.IsSnoozed ? string.Format(WorklistText.SnoozedUntil, i.SnoozedUntil!.Value.ToLocalTime()) : null),
            Value: i.Value > 0 ? IskText.Short(i.Value) : null, Under: haul ? Say.Volume(i.Volume) : null,
            Tone: i.Readiness switch { WorklistReadiness.Blocked => "bad", WorklistReadiness.Waiting => "warn", _ => null },
            Picture: Picture(i), Id: i.Key,
            Actions: [i.IsSnoozed ? new("back", PhoneText.WorkBringBack) : new("snooze", string.Format(PhoneText.WorkSetAsideFor, WorklistService.SnoozeHours))],
            More: Say.Filled([Say.Text(WorklistText.ColWhy, haul ? [] : Sentences.Of(i.Detail)), .. Stops(run, i), .. Planets(i), .. Manifest(run, i), Waiting(i)]));
    }

    /// <summary>A loop's stops as they are flown: what comes off, then what goes on.</summary>
    private IEnumerable<ScreenSection> Stops(WorklistRun run, WorklistItem i) => i.Stops.Select((stop, n) => Ticked(run, i, n, new($"{n + 1}. {stop.StationName}",
    [
        .. stop.DropOff.Select(l => Line(l, WorklistText.HaulStopDropOff, WorklistText.HaulStopFrom)),
        .. stop.PickUp.Select(l => Line(l, WorklistText.HaulStopPickUp, WorklistText.HaulStopFor)),
    ])));

    private static ScreenRow Line(WorklistStopLine l, string what, string other) =>
        new(PrintLabel.Name(l.TypeId, l.TypeName, l.Print), $"{what} · {string.Format(other, l.OtherName)}", l.Quantity.ToString("N0"), Say.Volume(l.Volume),
            Picture: Say.Type(l.TypeId, l.Print));

    private static IEnumerable<ScreenSection> Planets(WorklistItem i)
    {
        foreach (var p in i.Planets)
        {
            yield return Say.Text(p.Name, Sentences.Of(p.WhatToDo));
            if (p.TakeOff.Count > 0) yield return new(WorklistText.HaulStopPickUp, [.. p.TakeOff.Select(Line)]);
            if (p.Bring.Count > 0)   yield return new(WorklistText.HaulStopDropOff, [.. p.Bring.Select(Line)]);
        }
        if (i.Planets.Count > 0) yield return Say.Text("", i.Note);
    }

    /// <summary>What a trip carries; each of a courier's contracts by itself, as they are made one at a time.</summary>
    private IEnumerable<ScreenSection> Manifest(WorklistRun run, WorklistItem i)
    {
        if (i.IsLoop || i.Planets.Count > 0 || i.Lines.Count == 0) yield break;
        var contracts = i.Lines.Max(l => l.Contract);
        foreach (var lines in i.Lines.GroupBy(l => l.Contract).OrderBy(g => g.Key))
        {
            var section = new ScreenSection(contracts == 0 ? WorklistText.ManifestLabel : string.Format(WorklistText.HaulContractHeading, lines.Key, contracts), [.. lines.Select(Line)]);
            yield return i.TripStop([.. lines]) is null ? section : Ticked(run, i, lines.Key, section);
        }
    }

    private static ScreenRow Line(WorklistLine l) =>
        new(PrintLabel.Name(l.TypeId, l.TypeName, l.Print), l.Place.Length > 0 ? l.Place : null, l.Quantity.ToString("N0"), l.VolumeText.Length > 0 ? l.VolumeText : null,
            Picture: Say.Type(l.TypeId, l.Print));

    /// <summary>The jobs waiting on what a haul brings; those of one item with the same thing the matter are one line.</summary>
    private static ScreenSection Waiting(WorklistItem i) => new(WorklistText.WaitingOnThisLabel,
        [.. i.WaitingJobs.GroupBy(w => (w.TypeId, w.StatusText)).Select(g => new ScreenRow(PrintLabel.Name(g.Key.TypeId, g.First().TypeName, g.First().Print), g.Key.StatusText,
            g.Sum(w => w.Units) is > 0 and var units ? units.ToString("N0") : null, Picture: Say.Type(g.Key.TypeId, g.First().Print)))]);

    private static string? Picture(WorklistItem i)
    {
        const string server = "https://images.evetech.net/";
        if (i.PictureTypeId > 0 || i.TypeId > 0)
        {
            var type = i.PictureTypeId > 0 ? i.PictureTypeId : i.TypeId;
            return i.TypeImage is { } image ? string.Create(CultureInfo.InvariantCulture, $"types/{type}/{image}") : Say.Type(type, i.Print);
        }
        return i.IconUrl is { } url && url.StartsWith(server, StringComparison.Ordinal) ? url[server.Length..].Split('?')[0] : null;
    }

    // ── What is ticked off ───────────────────────────────────────────────────

    private ScreenSection Ticked(WorklistRun run, WorklistItem i, int part, ScreenSection section) =>
        IsTicked(run, i.Key, part)
            ? section with { Title = "✓ " + section.Title }
            : section with
            {
                Id = string.Create(CultureInfo.InvariantCulture, $"{part}:{i.Key}"),
                Actions = [i.IsCourierTrip ? new("contracted", WorklistText.HaulMarkContracted, PhoneText.WorkAskContracted) : new("hauled", WorklistText.HaulMarkHauled, PhoneText.WorkAskHauled)],
            };

    private bool IsTicked(WorklistRun run, string task, int part) => _ticked.TryGetValue((task, part), out var at) && at > run.StartedAt;

    private bool IsDone(WorklistRun run, WorklistItem i)
    {
        if (_ticked.IsEmpty || i.Kind != WorklistKind.Haul) return false;
        var parts = i.IsLoop ? Enumerable.Range(0, i.Stops.Count) : i.Lines.Select(l => l.Contract).Distinct();
        var any = false;
        foreach (var part in parts)
        {
            if (!IsTicked(run, i.Key, part)) return false;
            any = true;
        }
        return any;
    }

    public async Task<ActReply> ActAsync(ActRequest act, CancellationToken ct)
    {
        var run = worklist.Latest ?? throw new GoneException();
        if (act.Action is "snooze" or "back")
        {
            if (!run.AllItems.Any(i => i.Key == act.Row)) throw new GoneException();
            await worklist.SnoozeAsync(act.Row, act.Action == "back" ? null : AppClock.UtcNow.AddHours(WorklistService.SnoozeHours), ct).ConfigureAwait(false);
            return new();
        }

        if (act.Row.IndexOf(':') is var colon and > 0 && int.TryParse(act.Row[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var part)
            && run.AllItems.FirstOrDefault(i => i.Key == act.Row[(colon + 1)..]) is { } item && !IsTicked(run, item.Key, part)
            && (item.IsLoop ? item.Stops.ElementAtOrDefault(part) : item.TripStop([.. item.Lines.Where(l => l.Contract == part)])) is { } stop
            && act.Action == (item.IsCourierTrip ? "contracted" : "hauled"))
        {
            // ⚠️ Remembered first: a second tap while the first is being written down would deliver the goods twice.
            if (!_ticked.TryAdd((item.Key, part), AppClock.UtcNow) && IsTicked(run, item.Key, part)) return new();
            _ticked[(item.Key, part)] = AppClock.UtcNow;
            try
            {
                if (item.IsCourierTrip) await worklist.MarkContractedAsync(stop, ct: CancellationToken.None).ConfigureAwait(false);
                else await worklist.MarkHauledAsync(item.CharacterId, stop, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                _ticked.TryRemove((item.Key, part), out _);
                throw;
            }
            _ticked[(item.Key, part)] = AppClock.UtcNow;
            Build();
            return new();
        }
        throw new GoneException();
    }

    // ── Making a new one ─────────────────────────────────────────────────────

    private Task? Building { get { lock (_gate) return _building is { IsCompleted: false } ? _building : null; } }

    private void Build()
    {
        lock (_gate)
            if (_building is null or { IsCompleted: true })
                // Not on the question's own time: it goes on when the phone has long been answered.
                _building = Task.Run(async () =>
                {
                    try { await worklist.BuildAsync().ConfigureAwait(false); }
                    catch (Exception ex) { errors.Log("CompanionServer", "the worklist, for a phone", ex); }
                });
    }
}
