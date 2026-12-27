using System.Globalization;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>A planned route in words, the same wherever one is shown.</summary>
public static class RouteWords
{
    /// <summary>"12 jumps — 2 by jump bridge, 0 by wormhole · lowest security 0.4".</summary>
    public static string Summary(RoutePlan plan) => string.Format(MapText.RouteSummary, plan.Jumps, plan.BridgeJumps,
        plan.Steps.Count(s => s.Hop == RouteHop.Wormhole), plan.Steps.Min(s => s.Security).ToString("0.0", CultureInfo.CurrentCulture));

    /// <summary>How a step was reached.</summary>
    public static string Via(RouteStep s) => s.Hop switch
    {
        RouteHop.Start    => MapText.RouteViaStart,
        RouteHop.Gate     => MapText.RouteViaGate,
        RouteHop.Bridge   => s.Bridge is { Zone: not 0 } b ? string.Format(MapText.RouteViaBridgeZone, b.Zone, b.Multiplier) : MapText.RouteViaBridge,
        RouteHop.Wormhole => s.Wormhole is { } w ? string.Format(MapText.RouteViaWormhole, w.Signature, w.LandsOn) : MapText.RouteViaWormholeShort,
        _                 => "",
    };
}
