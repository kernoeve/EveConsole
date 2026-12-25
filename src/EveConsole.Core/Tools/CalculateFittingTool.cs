using System.Text.Json;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Services.Fitting;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Agent.Tools.Data;

/// <summary>What a ship fit does in space, worked out by the fitting tool's own engine.</summary>
public sealed class CalculateFittingTool(IDbContextFactory<AppDbContext> dbFactory, FittingWorkshop workshop) : IAgentTool
{
    private const int MostChars = 20_000;
    private static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(30);

    private readonly Lock _gate = new();
    private (Task<DogmaData> Data, DateTimeOffset At)? _kept;

    public string Name => "calculate_fitting";
    public string Description =>
        "What a ship fit does, from the app's fitting tool: CPU, power and slots used against what the hull has, damage, tank and "
        + "resistances, capacitor, speed, targeting and price. Takes the fit as EFT text, the block that starts with [Ship, Name]. With all "
        + "skills at V unless one of the player's own characters is named. Fits saved in the app are in the SavedFits table, as EFT text.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            eft = new { type = "string", description = "The fit in EFT format, module names in English." },
            character_name = new { type = "string", description = "Use this character's trained skills. One of the player's own, by full name." },
            skill_level = new { type = "integer", description = "With no character: every skill at this level, 0 to 5. 5 when left out." },
        },
        required = new[] { "eft" },
    };

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var eft = CalculateProductionTool.Text(input, "eft").Trim();
        if (!eft.StartsWith('[')) return CalculateProductionTool.Error("Give the fit as EFT text, starting with [Ship, Name].");
        if (eft.Length > MostChars) return CalculateProductionTool.Error("That is too long to be one fit.");

        var data = await GameDataAsync(ct).ConfigureAwait(false);
        EftFormat.ParseResult parsed;
        try { parsed = await EftFormat.ParseAsync(eft, data, ct).ConfigureAwait(false); }
        catch (FormatException ex) { return CalculateProductionTool.Error(ex.Message); }
        var fit = parsed.Fit;
        if (fit.ShipTypeId == 0) return CalculateProductionTool.Error("The hull in the first line is not a ship this knows.");

        SkillSet skills;
        var pilot = CalculateProductionTool.Text(input, "character_name").Trim();
        if (pilot.Length > 0)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var own = await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false);
            if (own.Find(c => c.Name.Equals(pilot, StringComparison.OrdinalIgnoreCase)) is not { } character)
                return CalculateProductionTool.Error($"None of the player's characters is called \"{pilot}\". There are: {string.Join(", ", own.Select(c => c.Name))}.");
            pilot  = character.Name;
            skills = new SkillSet(pilot, await workshop.SkillLevelsAsync(character.Id, ct).ConfigureAwait(false));
        }
        else
        {
            var level = (int)Math.Clamp(CalculateProductionTool.Number(input, "skill_level") ?? 5, 0, 5);
            skills = SkillSet.AllAt(data, level);
            pilot = $"every skill at {level}";
        }

        LaunchLimits.LaunchAll(fit);
        var engine = await DogmaEngine.CreateAsync(data, fit, skills, null, ct).ConfigureAwait(false);
        if (LaunchLimits.Apply(fit, engine)) engine = await DogmaEngine.CreateAsync(data, fit, skills, null, ct).ConfigureAwait(false);
        var prices = await workshop.PricesAsync(fit.AllTypeIds(), ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(Describe(engine, fit, pilot, prices, parsed.Unknown));
    }

    private static object Describe(DogmaEngine engine, FitDefinition fit, string pilot, FitPrices prices, IReadOnlyList<string> unknown)
    {
        var s       = new FitStats(engine);
        var weapons = s.Weapons();
        var tank    = s.Tank();
        var cap     = s.Capacitor();
        var slots   = new[] { FitSlot.High, FitSlot.Mid, FitSlot.Low, FitSlot.Rig, FitSlot.Subsystem, FitSlot.Service }
            .Where(x => s.Slots(x) > 0 || s.SlotsUsed(x) > 0)
            .ToDictionary(x => x.ToString().ToLowerInvariant(), x => Used(s.SlotsUsed(x), s.Slots(x)));

        // Only what the fit holds more of than its hull has: the figures below are for a fit that cannot be undocked.
        var over = new List<string>();
        void Check(string what, double used, double has) { if (used > has + 0.01) over.Add($"{what}: {used:0.##} of {has:0.##}"); }
        Check("CPU", s.CpuUsed, s.CpuOutput);
        Check("power grid", s.PowerUsed, s.PowerOutput);
        Check("calibration", s.CalibrationUsed, s.Calibration);
        Check("drone bay", s.DroneBayUsed, s.DroneBay);
        Check("cargo", s.CargoUsed, s.CargoCapacity);
        foreach (var x in Enum.GetValues<FitSlot>().Where(x => x != FitSlot.None)) Check($"{x.ToString().ToLowerInvariant()} slots", s.SlotsUsed(x), s.Slots(x));

        var ids = fit.Modules.Select(m => (m.TypeId, N: 1L)).Concat(fit.Drones.Select(d => (d.TypeId, N: (long)d.Count)))
            .Concat(fit.Cargo.Select(c => (c.TypeId, N: (long)c.Quantity))).Append((TypeId: fit.ShipTypeId, N: 1L)).ToList();

        return new
        {
            ship = engine.Ship.Type.Name, name = fit.Name, pilot,
            does_not_fit = over, names_not_known = unknown,
            cpu = Used(s.CpuUsed, s.CpuOutput), power_grid = Used(s.PowerUsed, s.PowerOutput), calibration = Used(s.CalibrationUsed, s.Calibration), slots,
            damage = new
            {
                weapon_dps = R(s.WeaponDps(weapons).Total), drone_dps = R(s.DroneDps(weapons).Total), fighter_dps = R(s.FighterDps(weapons).Total),
                total_dps = R(weapons.Sum(w => w.Dps.Total)), volley = R(s.Volley(weapons).Total),
                drones_launched = fit.Drones.Where(d => d.Active > 0).Select(d => $"{d.Active}x {engine.Data.Type(d.TypeId).Name}"),
            },
            tank = new
            {
                effective_hp = R(s.Ehp()), shield = Layer(s.Shield), armor = Layer(s.Armor), hull = Layer(s.Hull),
                hp_per_second = new { passive_shield = R(tank.PassiveShield), shield_boost = R(tank.ShieldBoost), armor_repair = R(tank.ArmorRepair), hull_repair = R(tank.HullRepair) },
                measured_against = "equal parts of the four damage types",
            },
            capacitor = new
            {
                capacity_gj = R(cap.Capacity), stable = cap.Stable,
                stable_at_percent = cap.Stable ? R(cap.StableFraction * 100) : (double?)null, lasts_seconds = cap.Stable ? (double?)null : R(cap.LastsSeconds),
            },
            speed_m_s = R(s.MaxVelocity), align_seconds = R(s.AlignTime), warp_au_s = R(s.WarpSpeed), signature_m = R(s.Signature),
            targeting = new { range_km = R(s.TargetRange / 1000), scan_resolution = R(s.ScanResolution), targets = (int)s.MaxLockedTargets },
            price = new
            {
                isk = R(ids.Sum(i => (prices.Of(i.TypeId) ?? 0) * i.N)), prices.Basis,
                without_a_price = ids.Where(i => prices.Of(i.TypeId) is null).Select(i => engine.Data.Type(i.TypeId).Name).Distinct(),
            },
        };
    }

    private static object Used(double used, double has) => new { used = R(used), has = R(has) };
    private static double R(double value) => double.IsFinite(value) ? Math.Round(value, 2) : 0;
    private static object Layer(LayerStats l) => new
    {
        hp = R(l.Hp),
        resist_percent = new { em = R((1 - l.EmResonance) * 100), thermal = R((1 - l.ThermalResonance) * 100), kinetic = R((1 - l.KineticResonance) * 100), explosive = R((1 - l.ExplosiveResonance) * 100) },
    };

    /// <summary>Kept a while: it is read whole from the database, and a question about a fit is seldom the only one.</summary>
    private Task<DogmaData> GameDataAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_kept is not { } kept || kept.Data.IsFaulted || AppClock.UtcNow - kept.At >= KeptFor)
                _kept = kept = (LoadAsync(), AppClock.UtcNow);
            return kept.Data.WaitAsync(ct);
        }

        async Task<DogmaData> LoadAsync() => (await workshop.LoadGameDataAsync(CancellationToken.None).ConfigureAwait(false)).Data;
    }
}
