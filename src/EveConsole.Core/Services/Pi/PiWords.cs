using EveConsole.Localization;

namespace EveConsole.Services.Pi;

/// <summary>What the screens call a colony's kind and state.</summary>
public static class PiWords
{
    public static string State(PiColonyState state) => state switch
    {
        PiColonyState.Action    => PiText.StateAction,
        PiColonyState.Attention => PiText.StateAttention,
        _                       => PiText.StateOk,
    };

    public static string Kind(PiColonyKind kind) => kind switch
    {
        PiColonyKind.Extractor => PiText.KindExtractor,
        PiColonyKind.Factory   => PiText.KindFactory,
        _                      => PiText.KindEmpty,
    };

    /// <summary>Every reason the chip says what it says, one per line.</summary>
    public static string Reasons(PiColonyAttention a)
    {
        var why = new List<string>();
        if (a.ExtractorsStopped)  why.Add(PiText.ReasonExtractorsStopped);
        if (a.ExtractorsStopping) why.Add(PiText.ReasonExtractorsStopping);
        if (a.StorageFull)        why.Add(PiText.ReasonStorageFull);
        if (a.StorageFilling)     why.Add(PiText.ReasonStorageFilling);
        if (a.InputsOut)          why.Add(PiText.ReasonInputsOut);
        if (a.InputsLow)          why.Add(PiText.ReasonInputsLow);
        if (a.OutputDestroyedFrom is { } destroyed) why.Add(string.Format(PiText.ReasonOutputDestroyed, PiFormat.When(destroyed)));
        if (a.RawOverflowFrom is { } overflow)      why.Add(string.Format(PiText.ReasonRawOverflow, PiFormat.When(overflow)));
        return why.Count == 0 ? PiText.ReasonNothingDue : string.Join("\n", why);
    }

    /// <summary>What a set of colonies needs between them, and what is waiting on them.</summary>
    public readonly record struct Totals(int Colonies, int Stopped, int Hauling, int Inputs, double WaitingVolume, double WaitingValue);

    public static Totals Total(IReadOnlyList<(PiColonyStatus Colony, PiColonyAttention Attention)> rows) => new(
        rows.Count,
        rows.Sum(r => r.Colony.Forecast.Extractors.Count(x => x.IsExpired)),
        rows.Count(r => r.Attention.StorageFull || r.Attention.StorageFilling),
        rows.Count(r => r.Colony.Forecast.Kind == PiColonyKind.Factory && (r.Attention.InputsOut || r.Attention.InputsLow)),
        rows.Sum(r => r.Colony.WaitingVolume),
        rows.Sum(r => r.Colony.WaitingValue));

    /// <summary>"22 colonies · 3 extractors stopped · 2 need hauling · 1 inputs low · 4,210 m³ of
    /// exports waiting, worth 1.20B ISK".</summary>
    public static string Summary(IReadOnlyList<(PiColonyStatus Colony, PiColonyAttention Attention)> rows)
    {
        var all = Total(rows);
        string C(string family, long n) => Plurals.Format(PiText.ResourceManager, family, n);
        return string.Join(PiText.SummarySeparator,
            C(nameof(PiText.SummaryColoniesOther), all.Colonies),
            C(nameof(PiText.SummaryStoppedOther), all.Stopped),
            C(nameof(PiText.SummaryHaulingOther), all.Hauling),
            C(nameof(PiText.SummaryInputsOther), all.Inputs),
            string.Format(PiText.SummaryWaiting, all.WaitingVolume.ToString("N0"), MarketFmt.Isk(all.WaitingValue)));
    }
}
