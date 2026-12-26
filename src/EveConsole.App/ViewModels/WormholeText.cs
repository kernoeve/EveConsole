using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>A wormhole system's class and effect, in words.</summary>
internal static class WormholeText
{
    private const int TheraClass = 12, ShatteredClass = 13, FirstDrifterClass = 14, LastDrifterClass = 18;

    public static string Class(WormholeInfo info)
    {
        if (info.Class == 0) return MapText.WormholeClassUnknown;
        var name = $"C{info.Class}";
        return info.Class switch
        {
            TheraClass                                    => string.Format(MapText.WormholeThera, name),
            >= FirstDrifterClass and <= LastDrifterClass  => string.Format(MapText.WormholeDrifter, name),
            _ when info.Shattered || info.Class == ShatteredClass => string.Format(MapText.WormholeShattered, name),
            _                                             => name,
        };
    }

    public static string Effect(WormholeInfo info) =>
        info.Effect is not { } effect ? info.EffectKnown ? MapText.EffectNone : MapText.EffectNotRead
        : effect.Name.Contains("Pulsar",      StringComparison.OrdinalIgnoreCase) ? MapText.EffectPulsar
        : effect.Name.Contains("Magnetar",    StringComparison.OrdinalIgnoreCase) ? MapText.EffectMagnetar
        : effect.Name.Contains("Red Giant",   StringComparison.OrdinalIgnoreCase) ? MapText.EffectRedGiant
        : effect.Name.Contains("Black Hole",  StringComparison.OrdinalIgnoreCase) ? MapText.EffectBlackHole
        : effect.Name.Contains("Cataclysmic", StringComparison.OrdinalIgnoreCase) ? MapText.EffectCataclysmic
        : effect.Name.Contains("Wolf",        StringComparison.OrdinalIgnoreCase) ? MapText.EffectWolfRayet
        : effect.Name;

    /// <summary>What the effect changes and by how much, one to a line; "" without an effect.</summary>
    public static string Changes(WormholeInfo info) => info.Effect is not { } effect ? "" :
        string.Join('\n', effect.Changes.Select(c => string.Format(MapText.EffectLine, NameOf(c), Percent(c))).Distinct());

    /// <summary>⚠️ The resistances are kept as a penalty in percent: 15 takes 15% away. All the rest are multipliers.</summary>
    private static string Percent(EffectChange c) =>
        $"{(IsResistance(c.AttributeId) ? -c.Value : (c.Value - 1) * 100):+0.#;-0.#;0}%";

    private static bool IsResistance(int attribute) => attribute is (>= 1465 and <= 1468) or (>= 1489 and <= 1492);

    /// <summary>In our own words: the game's names for these say little ("Damage multiplier multiplier"), or call a gain a penalty.</summary>
    private static string NameOf(EffectChange c) => c.AttributeId switch
    {
        146                => MapText.EffectShieldHp,
        148                => MapText.EffectArmorHp,
        169                => MapText.EffectInertia,
        237                => MapText.EffectTargeting,
        244                => MapText.EffectTracking,
        652                => MapText.EffectSignature,
        >= 1465 and <= 1468 => MapText.EffectArmorResist,
        1469               => MapText.EffectMissileVelocity,
        1470               => MapText.EffectShipVelocity,
        1482               => MapText.EffectDamage,
        1483               => MapText.EffectExplosionVelocity,
        1485               => MapText.EffectHeatDamage,
        1486               => MapText.EffectOverload,
        1487               => MapText.EffectSmartbombRange,
        1488               => MapText.EffectSmartbombDamage,
        >= 1489 and <= 1492 => MapText.EffectShieldResist,
        1493               => MapText.EffectSmallWeapons,
        1495               => MapText.EffectLocalArmorRep,
        1496               => MapText.EffectLocalShieldRep,
        1497               => MapText.EffectRemoteShieldRep,
        1498               => MapText.EffectRemoteArmorRep,
        1499               => MapText.EffectCapacitor,
        1500               => MapText.EffectCapRecharge,
        1840               => MapText.EffectRemoteCap,
        1966               => MapText.EffectNeut,
        1967               => MapText.EffectExplosionRadius,
        1968               => MapText.EffectPainter,
        1969               => MapText.EffectWeb,
        _                  => c.Name,
    };
}
