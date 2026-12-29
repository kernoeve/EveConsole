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
        var stowed   = Stowed(empty, PiRoom.Bring(empty, sd, PiEngine.DefaultHorizon.TotalDays, []), sd);
        var forecast = PiEngine.Forecast(t.Layout(sd, given, on.At, stowed), sd, on.At, on.Rate);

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

    /// <summary>The input shared out over the stores it is routed from, by the structure's place in the
    /// template: what only one store takes first.</summary>
    private static Dictionary<int, Dictionary<int, long>> Stowed(PiColonyForecast empty, PiBringPlan fill, PiStaticData sd)
    {
        // ⚠️ Not to the brim: what the factories make goes into the same stores, and a full one has no room for it.
        var free  = empty.Storage.ToDictionary(s => s.PinId, s => Math.Max(0, s.Capacity - empty.Layout.Routes
            .Where(r => r.DestinationPinId == s.PinId && empty.Factories.Any(f => f.PinId == r.SourcePinId)).Sum(r => r.Quantity * sd.VolumeOf(r.ContentTypeId))));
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
            // Evenly, so that no factory goes without beside one that has plenty.
            for (var n = 0; n < into.Count && left > 0; n++)
            {
                var some = Math.Min((left + into.Count - n - 1) / (into.Count - n), (long)(free[into[n]] / volume + 1e-6));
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
