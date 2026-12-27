using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services.Pi;
using static EveConsole.Services.CorpStructureWords;

namespace EveConsole.Services;

public sealed record CorpFuelLine(string Name, string OnHand, string PerDay, string Lasts, string RunsOut, string Source, FuelUrgency Urgency, int TypeId);
/// <summary>A band of the fit ("High slots") and what is in it.</summary>
public sealed record CorpFitBand(string Title, IReadOnlyList<CorpFitLine> Items);
/// <param name="ByHand">Entered by hand in the Structure Browser, where the assets did not reach.</param>
public sealed record CorpFitLine(string Name, string Quantity, bool ByHand, int TypeId);
/// <summary>One type in a Metenox's moon material bay, or the bay's total.</summary>
public sealed record CorpBayLine(string Name, string Units, string Volume, string Value, int TypeId, bool IsTotal = false);
public sealed record CorpServiceLine(string Name, string StateText, bool IsOnline);

/// <summary>One structure in words, as of <paramref name="now"/>: what the list says of it and what its page does.</summary>
/// <param name="read">How current the list it came from is: see <see cref="CorpListRead"/>.</param>
public sealed class CorpStructureSheet(CorpStructureInfo info, DateTimeOffset now, CorpListRead? read = null)
{
    public CorpStructureInfo Info => info;
    /// <summary>The list's last read, when it is no longer being read; null while it is current.</summary>
    public CorpListRead? StaleRead { get; } = read is { Stale: true } ? read : null;

    private readonly TimeSpan? _left = info.RunsOut is { } r ? r - now : null;
    private FuelUrgency Known => UrgencyOf(_left, info);

    // ── In the list ──────────────────────────────────────────────────────────

    /// <summary>The list was not read lately and the expiry it held has passed. ⚠️ That says nothing about the
    /// structure now — refuelled or not, it cannot be told — so it is a dash, not "out of fuel".</summary>
    public bool FuelUnknown => StaleRead is not null && Known == FuelUrgency.Out;
    public string? FuelTip => !FuelUnknown ? null
        : StaleRead!.ReadAt is { } readAt ? string.Format(CorpText.CsFuelUnknownTip, PiFormat.When(readAt)) : CorpText.CsFuelUnknownNeverTip;
    public FuelUrgency Urgency => FuelUnknown ? FuelUrgency.None : Known;

    public string FuelLeft => FuelUnknown || (!info.IsPowered && info.Kind == CorpStructureKind.Tower) ? "—"
        : _left is { } l ? (l > TimeSpan.Zero ? PiFormat.Duration(l) : CorpText.CsOutOfFuel)
        : info.Kind == CorpStructureKind.Upwell && !info.IsPowered ? (info.NeedsFuel ? CorpText.CsLowPower : CorpText.CsNoServices)
        : "—";
    public string RunsOutText => FuelUnknown ? "—" : info.RunsOut is { } at ? PiFormat.When(at) : "";

    /// <summary>Out of fuel first, then what cannot be told, then the least left; nothing to burn last.</summary>
    public double FuelSort => FuelUnknown ? -1e9
        : Known == FuelUrgency.Out ? -2e9 + Math.Max(-1e9, _left?.TotalHours ?? 0)
        : _left?.TotalHours ?? double.MaxValue;

    /// <summary>When the state it is in ends: a reinforcement, anchoring or onlining timer, or the unanchoring, which
    /// for an Upwell structure runs alongside its state rather than as one.</summary>
    public DateTimeOffset? Ends => info.Kind == CorpStructureKind.Tower
        ? (info.State == "reinforced" ? info.ReinforcedUntil : null) ?? info.UnanchorsAt
        : info.StateTimerEnd ?? info.UnanchorsAt;
    /// <summary>"Jan 3, 2027 01:08 (in 2d 4h)", or empty.</summary>
    public string StateEnds => Ends is not { } e ? "" : e > now ? string.Format(CorpText.CsWhenIn, PiFormat.When(e), PiFormat.Duration(e - now)) : PiFormat.When(e);
    public string StateText => info.UnanchorsAt is not null && info.Kind == CorpStructureKind.Upwell
        ? string.Format(CorpText.CsStateAndUnanchoring, StateLabel(info.State)) : StateLabel(info.State);

    public string ServicesText => info.Services.Count > 0 ? $"{info.Services.Count(s => s.IsOnline)} / {info.Services.Count}" : "";
    /// <summary>What is wrong against the fit, line by line. Empty when nothing is.</summary>
    public string FitTip => info.FitCheck is not { Known: true, HasProblems: true } fc ? ""
        : FitCheckAgainst(fc) + Environment.NewLine + string.Join(Environment.NewLine, FitCheckFields(fc).Select(f => $"{f.Label}: {f.Value}"));

    // ── Its page ─────────────────────────────────────────────────────────────

    public IReadOnlyList<CorpStructureField> FitCheck => info.FitCheck is { } fc ? FitCheckFields(fc) : [];

    public IReadOnlyList<CorpStructureField> Location
    {
        get
        {
            var i = info;
            var fields = new List<CorpStructureField>();
            fields.Add(new(CorpText.CsSystem, i.Security is { } sec ? $"{i.SystemName} ({SecurityLevel.Text(sec)})" : i.SystemName));
            if (i.RegionName.Length > 0) fields.Add(new(CorpText.CsRegion, i.RegionName));
            if (i.Place.Length > 0)
                fields.Add(new(i.Kind switch
                {
                    CorpStructureKind.Tower   => CorpText.CsMoon,
                    CorpStructureKind.Skyhook => CorpText.DenColPlanet,
                    _                         => CorpText.CsNearest,
                }, i.Place));
            return fields;
        }
    }

    public IReadOnlyList<CorpStructureField> Status
    {
        get
        {
            var (i, left, urgency) = (info, _left, Known);
            var fields = new List<CorpStructureField>();
            fields.Add(new(CorpText.CsState, StateText));
            if (StaleRead is { } stale)
                fields.Add(new(CorpText.CsListRead,
                    stale.ReadAt is { } readAt ? $"{PiFormat.When(readAt)} ({PiFormat.Relative(readAt, now)})" : CorpText.CsStaleNever,
                    FuelUrgency.Soon));
            if (FuelUnknown)
                fields.Add(new(CorpText.CsFuelRunsOut, FuelTip ?? "—"));
            else if (i.RunsOut is { } runsOut)
                fields.Add(new(CorpText.CsFuelRunsOut,
                    left > TimeSpan.Zero
                        ? string.Format(CorpText.CsWhenIn, PiFormat.When(runsOut), PiFormat.Duration(left!.Value))
                        : PiFormat.When(runsOut),
                    urgency));
            else if (i.Kind == CorpStructureKind.Upwell && !i.IsPowered && i.NeedsFuel)
                fields.Add(new(CorpText.CsFuelRunsOut, CorpText.CsLowPowerLong, FuelUrgency.Out));
            if (i.BlocksPerHour is { } bph)
                fields.Add(new(CorpText.CsBlocksPerDay,
                    string.Format(i.BurnFromTypeFit ? CorpText.CsPerDayPerHourTypeFit : CorpText.CsPerDayPerHour,
                                  (bph * 24).ToString("N0"), bph.ToString("0.#"))));
            if (i.FuelIskPerDay is { } isk)
                fields.Add(new(CorpText.CsFuelIskPerDay,
                    string.Format(CorpText.CsFuelIskValue, IskText.Short(isk))));
            if (i.StateTimerEnd is { } te)
                fields.Add(new(CorpText.CsStateTimer,
                    i.StateTimerStart is { } ts
                        ? $"{PiFormat.When(ts)} → {PiFormat.When(te)} ({PiFormat.Relative(te, now)})"
                        : $"{PiFormat.When(te)} ({PiFormat.Relative(te, now)})"));
            if (i.ReinforceHour is { } rh)
                fields.Add(new(CorpText.CsReinforceHour, string.Format(CorpText.CsHourUtc, rh)));
            if (i.NextReinforceHour is { } nrh && i.NextReinforceApply is { } apply)
                fields.Add(new(CorpText.CsNextReinforce,
                    string.Format(CorpText.CsNextReinforceValue, nrh, PiFormat.When(apply))));
            if (i.UnanchorsAt is { } ua)
                fields.Add(new(CorpText.CsUnanchors, $"{PiFormat.When(ua)} ({PiFormat.Relative(ua, now)})", FuelUrgency.Soon));
            if (i.OnlinedSince is { } os)
                fields.Add(new(CorpText.CsOnlineSince, PiFormat.When(os)));
            if (i.ReinforcedUntil is { } ru)
                fields.Add(new(CorpText.CsReinforcedUntil, $"{PiFormat.When(ru)} ({PiFormat.Relative(ru, now)})", FuelUrgency.Critical));
            if (i.StrontiumHours is { } sh)
                fields.Add(new(CorpText.CsStrontium, string.Format(CorpText.CsStrontiumHours, sh.ToString("0.#"))));
            if (i.ProfileId is { } pid)
                fields.Add(new(CorpText.CsProfile, pid.ToString(CultureInfo.CurrentCulture)));
            return fields;
        }
    }

    public IReadOnlyList<CorpFuelLine> Fuel
    {
        get
        {
            var i = info;
            var lines = new List<CorpFuelLine>();
            foreach (var f in i.Fuel)
            {
                var perHour = f.PerHour;
                var fuelLeft = f.RunsOut is { } fro ? fro - now : (TimeSpan?)null;
                string source;
                if (f.ExpectedPerHour is not null && f.MeasuredPerHour is { } m)
                {
                    source = string.Format(CorpText.CsSourceBoth, (m * 24).ToString("N0"), PiFormat.Duration(f.MeasuredOver));
                }
                else if (f.ExpectedPerHour is not null) source = CorpText.CsSourceExpected;
                else if (f.MeasuredPerHour is not null)
                {
                    source = string.Format(CorpText.CsSourceMeasured, PiFormat.Duration(f.MeasuredOver));
                }
                else source = CorpText.CsSourceMeasuring;

                // Expected and the game's fuel expiry disagreeing by more than an hour's rounding:
                // say so, rather than show a burn the run-out date contradicts.
                if (f.ExpectedPerHour is { } ex && f.ImpliedPerHour is { } im && Math.Abs(ex - im) > Math.Max(0.6, ex * 0.05))
                    source = string.Format(CorpText.CsSourceImplied, source, (im * 24).ToString("N0"));

                lines.Add(new(
                    f.Name,
                    f.OnHandNow(now).ToString("N0", CultureInfo.CurrentCulture),
                    perHour is { } p ? (p * 24).ToString("N0", CultureInfo.CurrentCulture) : "—",
                    fuelLeft is { } fl ? (fl > TimeSpan.Zero ? PiFormat.Duration(fl) : CorpText.CsOutOfFuel)
                                       : perHour is 0 ? CorpText.CsNotBurning : "—",
                    f.RunsOut is { } at ? PiFormat.When(at) : "",
                    source,
                    perHour is > 0 ? UrgencyOf(fuelLeft, i) : FuelUrgency.None,
                    f.TypeId));
            }
            return lines;
        }
    }
    public string FuelNote => info.Fuel.Count == 0
        ? (info.Kind == CorpStructureKind.Tower ? CorpText.CsNoFuelTower : CorpText.CsNoFuelUpwell)
        : info.Kind == CorpStructureKind.Tower ? CorpText.CsFuelNoteTower : CorpText.CsFuelNoteUpwell;

    public IReadOnlyList<CorpServiceLine> Services => [.. info.Services.Select(s => new CorpServiceLine(s.Name, ServiceStateLabel(s.State), s.IsOnline))];

    public IReadOnlyList<CorpFitBand> Fit => [.. info.Fit.GroupBy(f => f.Band).Select(g => new CorpFitBand(BandTitle(g.Key),
        [.. g.Select(f => new CorpFitLine(f.Name, f.Quantity > 1 ? f.Quantity.ToString("N0", CultureInfo.CurrentCulture) : "", f.ByHand, f.TypeId))]))];
    public string FitNote => info.Fit.Count > 0
        ? (info.Fit.Any(f => f.ByHand) ? CorpText.CsFitByHandNote : "")
        : info.Kind == CorpStructureKind.Tower
            ? (info.FitKnown ? CorpText.CsTowerNoModules : CorpText.CsTowerModulesUnknown)
            : (info.FitKnown ? CorpText.CsNothingFitted : CorpText.CsFitUnknown);

    /// <summary>What a drill has under way.</summary>
    public IReadOnlyList<CorpStructureField> Moon
    {
        get
        {
            var i = info;
            var fields = new List<CorpStructureField>();
            if (i.Extraction is { } x)
            {
                fields.Add(new(CorpText.CsExtractionStarted, PiFormat.When(x.ExtractionStartTime)));
                fields.Add(new(CorpText.CsChunkArrives, $"{PiFormat.When(x.ChunkArrivalTime)} ({PiFormat.Relative(x.ChunkArrivalTime, now)})"));
                fields.Add(new(CorpText.CsNaturalDecay, $"{PiFormat.When(x.NaturalDecayTime)} ({PiFormat.Relative(x.NaturalDecayTime, now)})"));
            }
            return fields;
        }
    }
    public IReadOnlyList<CorpBayLine> MoonBay
    {
        get
        {
            var i = info;
            var lines = new List<CorpBayLine>();
            var c = CultureInfo.CurrentCulture;
            foreach (var m in i.MoonBay)
                lines.Add(new(m.Name, m.Quantity.ToString("N0", c), M3(m.Volume),
                    m.Value is { } v ? IskText.Short(v) : "—", m.TypeId));
            var bayVolume = i.MoonBay.Sum(m => m.Volume);
            if (i.MoonBay.Count > 1)
                lines.Add(new(CorpText.CsBayTotal, "", M3(bayVolume),
                    IskText.Short(i.MoonBay.Sum(m => m.Value ?? 0)), 0, IsTotal: true));
            return lines;
        }
    }
    private static string M3(double v) => v.ToString(v < 100 ? "N1" : "N0", CultureInfo.CurrentCulture);
    private double BayVolume => info.MoonBay.Sum(m => m.Volume);
    /// <summary>How full the bay is, of 100. ⚠️ Nothing where the corporation's assets are not read: an empty list is then not an empty bay.</summary>
    public double MoonBayPct => info.MoonBayCapacity is > 0 and var cap && info.FitKnown ? Math.Min(100, 100 * BayVolume / cap) : 0;
    public string MoonBayFill => info.MoonBayCapacity is > 0 and var cap && info.FitKnown
        ? string.Format(CorpText.CsBayFill, M3(BayVolume), cap.ToString("N0", CultureInfo.CurrentCulture), MoonBayPct.ToString("0.#", CultureInfo.CurrentCulture)) : "";

    /// <summary>A skyhook: producing or not, workforce, theft window.</summary>
    public IReadOnlyList<CorpStructureField> Skyhook
    {
        get
        {
            var i = info;
            var fields = new List<CorpStructureField>();
            if (i.Kind != CorpStructureKind.Skyhook) return fields;
            var c = CultureInfo.CurrentCulture;
            fields.Add(new(CorpText.CsSkyActive, i.ReadAt is null ? CorpText.CsSkyNotRead : YesNo(i.SkyhookActive),
                i.ReadAt is not null && !i.SkyhookActive ? FuelUrgency.Soon : FuelUrgency.None));
            if (i.Workforce is { } wf) fields.Add(new(CorpText.CsSkyWorkforce, wf.ToString("N0", c)));
            if (i.TheftStart is { } ts && i.TheftEnd is { } tend)
            {
                var open = ts <= now && now < tend;
                fields.Add(new(CorpText.CsSkyTheft,
                    open ? string.Format(CorpText.CsSkyTheftOpen, PiFormat.When(tend), PiFormat.Relative(tend, now))
                         : string.Format(CorpText.CsSkyTheftWindow, PiFormat.When(ts), PiFormat.When(tend), PiFormat.Relative(ts, now)),
                    open ? FuelUrgency.Critical : FuelUrgency.None));
            }
            if (i.ReadAt is { } ra) fields.Add(new(CorpText.CsSkyRead, PiFormat.When(ra)));
            return fields;
        }
    }
    /// <summary>Its reagents: secured, unsecured, and as of when.</summary>
    public IReadOnlyList<CorpBayLine> Reagents => info.Kind != CorpStructureKind.Skyhook ? [] : [.. info.Reagents.Select(r => new CorpBayLine(r.Name,
        r.Secured.ToString("N0", CultureInfo.CurrentCulture), r.Unsecured.ToString("N0", CultureInfo.CurrentCulture), PiFormat.When(r.LastCycle), r.TypeId))];
    /// <summary>The user's own dens on it.</summary>
    public IReadOnlyList<CorpStructureField> Dens => info.Kind != CorpStructureKind.Skyhook ? [] : [.. info.Dens.Select(den => new CorpStructureField(den.Owner,
        DenLine(den.State, den.AnarchyLevel, den.AnarchyAmount, den.DevelopmentLevel, den.DevelopmentAmount, den.Infomorphs),
        den.AnarchyLevel >= info.AnarchyAlertLevel ? FuelUrgency.Critical : FuelUrgency.None))];

    /// <summary>A starbase's settings; none where nobody may read them.</summary>
    public IReadOnlyList<CorpStructureField> Tower
    {
        get
        {
            var fields = new List<CorpStructureField>();
            if (info.Settings is not { } d) return fields;
            fields.Add(new(CorpText.CsTowerCorpAccess,     YesNo(d.AllowCorporationMembers)));
            fields.Add(new(CorpText.CsTowerAllianceAccess, YesNo(d.AllowAllianceMembers)));
            fields.Add(new(CorpText.CsTowerUseAllianceStandings, YesNo(d.UseAllianceStandings)));
            if (d.AttackStandingThreshold is { } st)
                fields.Add(new(CorpText.CsTowerAttackStanding, st.ToString("0.0#", CultureInfo.CurrentCulture)));
            if (d.AttackSecurityThreshold is { } ss)
                fields.Add(new(CorpText.CsTowerAttackSecurity, ss.ToString("0.0#", CultureInfo.CurrentCulture)));
            fields.Add(new(CorpText.CsTowerAttackAtWar,     YesNo(d.AttackIfAtWar)));
            fields.Add(new(CorpText.CsTowerAttackDropping,  YesNo(d.AttackIfSecurityDropping)));
            fields.Add(new(CorpText.CsTowerRoleAnchor,      RoleLabel(d.Anchor)));
            fields.Add(new(CorpText.CsTowerRoleUnanchor,    RoleLabel(d.Unanchor)));
            fields.Add(new(CorpText.CsTowerRoleOnline,      RoleLabel(d.Online)));
            fields.Add(new(CorpText.CsTowerRoleOffline,     RoleLabel(d.Offline)));
            fields.Add(new(CorpText.CsTowerRoleFuelView,    RoleLabel(d.FuelBayView)));
            fields.Add(new(CorpText.CsTowerRoleFuelTake,    RoleLabel(d.FuelBayTake)));
            fields.Add(new(CorpText.CsTowerSettingsRead,    PiFormat.When(d.PulledAt)));
            return fields;
        }
    }
}
