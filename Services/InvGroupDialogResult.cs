namespace EveConsole.Services;

/// <summary>An inventory group as its dialog hands it back to be saved.</summary>
public record InvGroupDialogResult(
    string Name,
    string Scope,
    long?  LocationId,
    string LocationName,
    bool   IncludeAssets,
    bool   IncludeIndustryJobs,
    bool   IncludeMarketBuyOrders,
    bool   IncludeContractsBuying,
    bool   PackagedOnly,
    int    Multiplier,
    int?   CollectionId = null,
    bool   IncludeMarketSellOrders = false,
    bool   IncludeContractsSelling = false);
