namespace EveConsole.Services.Pi;

/// <summary>Why a colony wants a visit, most urgent first.</summary>
public enum PiVisitReason
{
    ExtractorsStopped,
    InputsOut,
    StorageFull,
    InputsLow,
    StorageFilling,
    ExtractorsStopping,
    /// <summary>Nothing due: on the list only because somebody is in the system anyway.</summary>
    None,
}

/// <summary>What to bring to one colony, no more than there is room for.</summary>
/// <param name="Days">How many days of running were asked for.</param>
/// <param name="Covers">How many days the colony then has, what is on hand included.</param>
/// <param name="Limited">Less than asked for, because no more fits.</param>
public sealed record PiBringPlan(IReadOnlyList<(int TypeId, long Quantity)> Items, double Days, double Covers, bool Limited)
{
    public static readonly PiBringPlan None = new([], 0, 0, false);

    /// <summary>It needs input and there is no room for any.</summary>
    public bool NoRoom => Limited && Items.Count == 0;
}

/// <summary>What there is to do at one colony.</summary>
public sealed record PiColonyVisit(PiColonyStatus Colony, PiColonyAttention Attention, PiVisitReason Reason)
{
    /// <summary>Its extractors want a new program.</summary>
    public bool Restart { get; init; }

    /// <summary>Output to take off, by type (estimated).</summary>
    public IReadOnlyDictionary<int, long> TakeOff { get; init; } = new Dictionary<int, long>();

    public PiBringPlan Bring { get; init; } = PiBringPlan.None;

    public bool HasWork => Restart || TakeOff.Count > 0 || Bring.Items.Count > 0 || Bring.NoRoom;
}

/// <summary>One character's stop in one system: every planet there with something to do.</summary>
public sealed record PiSystemVisit(long CharacterId, string CharacterName, int SolarSystemId, string SystemName,
                                   IReadOnlyList<PiColonyVisit> Planets)
{
    /// <summary>The most urgent of its planets' reasons.</summary>
    public PiVisitReason Reason => Planets.Min(p => p.Reason);
}

public enum PiComingKind { ExtractorsEnd, StorageFills, InputRunsOut }

/// <summary>Something that will happen, or has, on a colony.</summary>
/// <param name="TypeId">What the extractor brings up, or the input that runs out; 0 where there is none to name.</param>
/// <param name="PinTypeId">The storage or launchpad that fills; 0 otherwise.</param>
public sealed record PiComing(DateTimeOffset At, PiColonyStatus Colony, PiComingKind Kind, int TypeId, int PinTypeId)
{
    /// <summary>⚠️ Extractor times are exact; storage and input times are worked out from the last
    /// time the colony was saved in the game.</summary>
    public bool IsEstimate => Kind != PiComingKind.ExtractorsEnd;
}

/// <summary>One input across every visit: how much is wanted, and what there is of it already.</summary>
/// <param name="OnColonies">Made on the player's own colonies and waiting to be taken off (estimated).</param>
public sealed record PiInputSupply(int TypeId, long Wanted, long OnColonies, long InAssets)
{
    public long Missing => Math.Max(0, Wanted - OnColonies - InAssets);
}

/// <summary>How much input a planet has room for.</summary>
public static class PiRoom
{
    /// <summary>
    /// The input that gives a colony <paramref name="days"/> days of running from the forecast's
    /// moment, less what is on hand — cut to the most days whose input all fits.
    ///
    /// <para>Every input is cut to the same number of days: a factory stops for want of one of
    /// them, so more of the others buys nothing. An input fits where a route takes it on to a
    /// factory; on a colony whose routes say nothing, in a launchpad.</para>
    /// </summary>
    /// <param name="takenOff">Types taken off on the same visit, whose room is free by then.</param>
    public static PiBringPlan Bring(PiColonyForecast f, PiStaticData sd, double days, IReadOnlyCollection<int> takenOff)
    {
        var inputs = f.Inputs.Where(i => i.PerDay > 0).OrderBy(i => i.TypeId).ToList();
        if (inputs.Count == 0 || days <= 0) return PiBringPlan.None;

        var free = f.Storage.ToDictionary(s => s.PinId, s => Math.Max(0,
            s.Capacity - s.UsedAt + s.ContentsAt.Where(c => takenOff.Contains(c.Key)).Sum(c => c.Value * sd.VolumeOf(c.Key))));
        var pads   = f.Storage.Where(s => s.Kind == PiPinKind.Launchpad).Select(s => s.PinId).ToList();
        var stores = inputs.Select(i =>
        {
            var routed = f.Layout.Routes.Where(r => r.ContentTypeId == i.TypeId && free.ContainsKey(r.SourcePinId))
                .Select(r => r.SourcePinId).ToHashSet();
            return routed.Count > 0 ? routed : pads.Count > 0 ? [.. pads] : free.Keys.ToHashSet();
        }).ToList();

        long Units(PiInputForecast i, double d) => Math.Max(0, (long)Math.Ceiling(i.PerDay * d) - i.OnHandAt);

        // Every set of inputs has to fit in the stores that take any of them; then, and only then,
        // there is a way to share them out.
        bool Fits(double d)
        {
            var volumes = inputs.Select(i => Units(i, d) * sd.VolumeOf(i.TypeId)).ToList();
            for (var set = 1; set < 1 << inputs.Count; set++)
            {
                double wanted = 0;
                var into = new HashSet<long>();
                for (var n = 0; n < inputs.Count; n++)
                    if ((set & 1 << n) != 0 && volumes[n] > 0) { wanted += volumes[n]; into.UnionWith(stores[n]); }
                if (wanted > into.Sum(p => free[p]) + 1e-6) return false;
            }
            return true;
        }

        var most = days;
        var limited = !Fits(days);
        if (limited)
        {
            double low = 0, high = days;
            // Zero days asks for nothing, so it always fits. To the nearest minute or so.
            for (var i = 0; i < 24; i++)
            {
                var mid = (low + high) / 2;
                if (Fits(mid)) low = mid; else high = mid;
            }
            most = low;
        }

        var items  = inputs.Select(i => (i.TypeId, Quantity: Units(i, most))).Where(i => i.Quantity > 0).ToList();
        var covers = inputs.Min(i => (i.OnHandAt + Units(i, most)) / i.PerDay);
        return new PiBringPlan(items, days, Math.Min(days, covers), limited);
    }
}

/// <summary>
/// Which colonies to visit and what to do there. Pure: colonies forecast to a moment in, visits
/// out. The Worklist asks it what is due now and the PI tool what a chosen login would find, so
/// the two work an amount out the same way.
/// </summary>
public static class PiVisitPlanner
{
    /// <summary>
    /// What wants doing now: a system is on the list when something on one of its planets has
    /// stopped, filled or run out, or will within the lead times. Once it is, its other planets
    /// come too where their output is worth collecting.
    /// </summary>
    public static List<PiSystemVisit> Due(IReadOnlyList<PiColonyStatus> colonies, PiThresholds t, PiStaticData sd)
        => BySystem(colonies.Select(c => DueAt(c, t, sd)).Where(v => v.HasWork))
            .Where(s => s.Reason != PiVisitReason.None)
            .ToList();

    private static PiColonyVisit DueAt(PiColonyStatus c, PiThresholds t, PiStaticData sd)
    {
        var f       = c.Forecast;
        var a       = PiColonyAttention.For(f, t);
        var output  = PiHauls.OutputOnHand(f);
        var restart = a.ExtractorsStopped || a.ExtractorsStopping;
        var filling = output.Count > 0 && (a.StorageFull || a.StorageFilling);
        var takeOff = filling || output.Count > 0 && PiHauls.WorthCollecting(f, sd);

        var bring = PiBringPlan.None;
        if (a.InputsOut || a.InputsLow)
        {
            bring = PiRoom.Bring(f, sd, t.InputDays, takeOff ? output.Keys : []);
            // Output in the way of input is worth taking off however little it is.
            if (bring.Limited && !takeOff && output.Count > 0)
            {
                takeOff = true;
                bring   = PiRoom.Bring(f, sd, t.InputDays, output.Keys);
            }
        }
        var input = bring.Items.Count > 0 || bring.NoRoom;

        var reason = a.ExtractorsStopped        ? PiVisitReason.ExtractorsStopped
                   : input && a.InputsOut       ? PiVisitReason.InputsOut
                   : filling && a.StorageFull   ? PiVisitReason.StorageFull
                   : input                      ? PiVisitReason.InputsLow
                   : filling                    ? PiVisitReason.StorageFilling
                   : restart                    ? PiVisitReason.ExtractorsStopping
                   :                              PiVisitReason.None;

        return new PiColonyVisit(c, a, reason) { Restart = restart, TakeOff = takeOff ? output : [], Bring = bring };
    }

    /// <summary>
    /// What a login at the forecasts' moment would find and do, to leave every colony running for
    /// <paramref name="days"/> days: extractors that would stop before then restarted, all output
    /// taken off, and input brought.
    /// </summary>
    public static List<PiSystemVisit> AtLogin(IReadOnlyList<PiColonyStatus> colonies, int days, PiThresholds t, PiStaticData sd)
        => BySystem(colonies.Select(c =>
            {
                var f       = c.Forecast;
                var a       = PiColonyAttention.For(f, t);
                var restart = f.Kind == PiColonyKind.Extractor && f.ExtractorsStopAt is { } stop && stop <= f.At + TimeSpan.FromDays(days);
                var output  = PiHauls.OutputOnHand(f);
                var bring   = PiRoom.Bring(f, sd, days, output.Keys);
                var reason  = a.ExtractorsStopped ? PiVisitReason.ExtractorsStopped
                            : a.InputsOut         ? PiVisitReason.InputsOut
                            : a.StorageFull       ? PiVisitReason.StorageFull
                            : a.InputsLow         ? PiVisitReason.InputsLow
                            : a.StorageFilling    ? PiVisitReason.StorageFilling
                            : restart             ? PiVisitReason.ExtractorsStopping
                            :                       PiVisitReason.None;
                return new PiColonyVisit(c, a, reason) { Restart = restart, TakeOff = output, Bring = bring };
            })
            .Where(v => v.HasWork));

    private static List<PiSystemVisit> BySystem(IEnumerable<PiColonyVisit> visits)
        => visits
            .GroupBy(v => (v.Colony.CharacterId, v.Colony.SolarSystemId))
            .Select(g =>
            {
                var first = g.First().Colony;
                return new PiSystemVisit(first.CharacterId, first.CharacterName, first.SolarSystemId, first.SystemName,
                                         [.. g.OrderBy(v => v.Colony.PlanetId)]);
            })
            .OrderBy(s => s.CharacterName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.CharacterId).ThenBy(s => s.SolarSystemId)
            .ToList();

    /// <summary>Everything ahead on every colony within the forecast's horizon, and what has
    /// happened already, soonest first.</summary>
    public static List<PiComing> Coming(IReadOnlyList<PiColonyStatus> colonies)
        => colonies.SelectMany(c =>
            {
                var f = c.Forecast;
                return f.Extractors.Where(x => x.ExpiryTime is { } end && end <= f.HorizonEnd)
                        .Select(x => new PiComing(x.ExpiryTime!.Value, c, PiComingKind.ExtractorsEnd, x.ProductTypeId ?? 0, 0))
                    .Concat(f.Storage.Where(s => s.FullAt is not null)
                        .Select(s => new PiComing(s.FullAt!.Value, c, PiComingKind.StorageFills, 0, s.TypeId)))
                    .Concat(f.Inputs.Where(i => i.RunsOutAt is not null)
                        .Select(i => new PiComing(i.RunsOutAt!.Value, c, PiComingKind.InputRunsOut, i.TypeId, 0)));
            })
            .Distinct()
            .OrderBy(x => x.At).ThenBy(x => x.Colony.CharacterName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Colony.PlanetId).ThenBy(x => x.Kind)
            .ToList();

    /// <summary>Every input the visits bring, against what waits on any of the player's colonies
    /// and what is in their assets.</summary>
    public static List<PiInputSupply> Supply(IReadOnlyList<PiSystemVisit> visits, IReadOnlyList<PiColonyStatus> colonies,
                                             IReadOnlyDictionary<int, long> assets)
    {
        var waiting = colonies.SelectMany(c => PiHauls.OutputOnHand(c.Forecast))
            .GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
        return visits.SelectMany(v => v.Planets).SelectMany(p => p.Bring.Items)
            .GroupBy(i => i.TypeId).OrderBy(g => g.Key)
            .Select(g => new PiInputSupply(g.Key, g.Sum(i => i.Quantity), waiting.GetValueOrDefault(g.Key), assets.GetValueOrDefault(g.Key)))
            .ToList();
    }
}
