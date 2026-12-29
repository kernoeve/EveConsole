namespace EveConsole.Services.Pi;

/// <summary>What ends the time a colony can be left alone.</summary>
public enum PiAloneUntil { ExtractorsStop, InputRunsOut, StorageFull, Longer }

/// <summary>
/// What a template would do if it were built: worked out by the engine that watches the real colonies,
/// on a colony made of the template with new programs and all the input it has room for.
/// </summary>
public sealed class PiTemplateFigures
{
    public required PiTemplate            Template { get; init; }
    public required PiTemplateAssumptions Given    { get; init; }
    public PiCapacity?                    Capacity { get; init; }
    public required PiColonyForecast      Forecast { get; init; }
    public required PiEconomics           Economics { get; init; }
    public IReadOnlyList<PiTemplateProblem> Problems { get; init; } = [];

    /// <summary>How long from the last visit until something stops or is thrown away: a program over, an
    /// input used up, or a store full. No longer than the engine looks ahead.</summary>
    public TimeSpan      Alone { get; init; }
    public PiAloneUntil  Until { get; init; }

    public PiColonyKind Kind => Forecast.Kind;
    /// <summary>⚠️ Its extractors are a guess; a factory's figures are not.</summary>
    public bool IsEstimate => Kind == PiColonyKind.Extractor;

    /// <summary>What the figures of any template need: static data, prices, and what the customs office takes.</summary>
    public sealed record Setting(PiStaticData Data, IReadOnlyDictionary<int, double> Prices, PiChargeRate Rate, DateTimeOffset At);

    public static PiTemplateFigures For(PiTemplate t, PiTemplateAssumptions given, Setting on)
    {
        var sd       = on.Data;
        var layout   = t.Layout(sd, given, on.At);
        var capacity = PiCapacity.For(layout, sd, t.RadiusMetres);

        // As it stands after a visit: all the input it has room for, and nothing else.
        var empty    = PiEngine.Forecast(layout, sd, on.At, on.Rate, TimeSpan.Zero);
        var fill     = PiRoom.Bring(empty, sd, PiEngine.DefaultHorizon.TotalDays, []);
        PiColonyForecast With(PiBringPlan plan, double days) => PiEngine.Forecast(t.Layout(sd, given, on.At, Stowed(empty, plan, sd, days)), sd, on.At, on.Rate);
        var forecast = With(fill, 0);
        // ⚠️ With several stores the input may all be drawn from one while the output goes into another, which
        // is then full at once. Whoever fills those leaves room for all that will be made, and takes a little
        // less input: that counts when it lasts longer.
        if (forecast.StorageFullAt is { } full && full < (forecast.InputsRunOutAt ?? DateTimeOffset.MaxValue) && fill.Covers > 0)
        {
            var takes = fill.Items.Sum(i => i.Quantity * sd.VolumeOf(i.TypeId)) / fill.Covers;
            var days  = fill.Covers * takes / (takes + empty.Storage.Sum(s => MadeInto(empty, s.PinId, sd, 1)));
            var roomy = With(PiRoom.Bring(empty, sd, days, []), days);
            if ((roomy.StorageFullAt ?? DateTimeOffset.MaxValue) > full) forecast = roomy;
        }

        var (alone, until) = (PiEngine.DefaultHorizon, PiAloneUntil.Longer);
        void Ends(DateTimeOffset? when, PiAloneUntil why)
        {
            if (when is { } at && at - on.At is var after && after < alone) (alone, until) = (after < TimeSpan.Zero ? TimeSpan.Zero : after, why);
        }
        Ends(forecast.ExtractorsStopAt, PiAloneUntil.ExtractorsStop);
        Ends(forecast.InputsRunOutAt,   PiAloneUntil.InputRunsOut);
        Ends(forecast.StorageFullAt,    PiAloneUntil.StorageFull);

        return new PiTemplateFigures
        {
            Template = t, Given = given, Capacity = capacity, Forecast = forecast,
            Economics = PiEconomics.For(forecast, on.Prices),
            Problems  = PiTemplateCheck.For(t, sd, capacity, given),
            Alone = alone, Until = until,
        };
    }

    /// <summary>The room, in cubic metres, that what factories put into a store takes: a cycle of each at
    /// least, and that many days of them.</summary>
    private static double MadeInto(PiColonyForecast f, long store, PiStaticData sd, double days)
    {
        double room = 0;
        foreach (var r in f.Layout.Routes.Where(r => r.DestinationPinId == store))
            if (f.Factories.FirstOrDefault(x => x.PinId == r.SourcePinId)?.SchematicId is { } id && sd.Schematics.TryGetValue(id, out var made) && made.CycleSeconds > 0)
                room += r.Quantity * sd.VolumeOf(r.ContentTypeId) * Math.Max(1, days * 86_400 / made.CycleSeconds);
        return room;
    }

    /// <summary>The input shared out over the stores it is routed from, by the structure's place in the
    /// template: what only one store takes first.</summary>
    /// <param name="days">How many days of output to leave room for.</param>
    private static Dictionary<int, Dictionary<int, long>> Stowed(PiColonyForecast empty, PiBringPlan fill, PiStaticData sd, double days)
    {
        // ⚠️ Not to the brim: what the factories make goes into the same stores, and a full one has no room for it.
        var free  = empty.Storage.ToDictionary(s => s.PinId, s => Math.Max(0, s.Capacity - MadeInto(empty, s.PinId, sd, days)));
        var pads  = empty.Storage.Where(s => s.Kind == PiPinKind.Launchpad).Select(s => s.PinId).ToList();
        var stock = new Dictionary<int, Dictionary<int, long>>();
        List<long> Into(int type)
        {
            var routed = empty.Layout.Routes.Where(r => r.ContentTypeId == type && free.ContainsKey(r.SourcePinId)).Select(r => r.SourcePinId).Distinct().ToList();
            return routed.Count > 0 ? routed : pads.Count > 0 ? pads : [.. free.Keys];
        }
        foreach (var (type, quantity, into) in fill.Items.Select(i => (i.TypeId, i.Quantity, Into(i.TypeId))).OrderBy(i => i.Item3.Count).ThenBy(i => i.TypeId))
        {
            var left   = quantity;
            var volume = sd.VolumeOf(type);
            // Evenly, so that no factory goes without beside one that has plenty; then what one had no room for
            // goes where there is some.
            for (var i = 0; i < 2 * into.Count && left > 0; i++)
            {
                var n     = i % into.Count;
                var share = i < into.Count ? (left + into.Count - n - 1) / (into.Count - n) : left;
                var some  = Math.Min(share, (long)(free[into[n]] / volume + 1e-6));
                if (some <= 0) continue;
                free[into[n]] -= some * volume;
                left          -= some;
                if (!stock.TryGetValue((int)into[n] - 1, out var held)) stock[(int)into[n] - 1] = held = [];
                held[type] = held.GetValueOrDefault(type) + some;
            }
        }
        return stock;
    }
}
