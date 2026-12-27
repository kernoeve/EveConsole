using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>How <see cref="MarketOrdersService"/>'s orders read, for each of the screens that lists them.</summary>
public static class MarketOrderWords
{
    /// <summary>What an open order needs, in a word or two.</summary>
    public static string State(OpenOrder o) => o.State switch
    {
        OrderState.Beaten   => o.IsBuy ? MarketText.OrderStateOutbid : MarketText.OrderStateUndercut,
        OrderState.Expiring => MarketText.OrderStateExpiring,
        OrderState.Low      => MarketText.OrderStateLow,
        OrderState.Best     => MarketText.OrderStateBest,
        _                   => MarketText.OrderStateUnknown,
    };
}
