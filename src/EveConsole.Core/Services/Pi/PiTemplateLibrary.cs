using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Pi;

/// <summary>A template of the library.</summary>
/// <param name="Given">What its extractors are taken to bring up; the usual figure where none was typed in.</param>
/// <param name="OwnFigure">Whether the units a head brings up were typed in for this one.</param>
public sealed record PiLibraryTemplate(int Id, PiTemplate Template, PiTemplateAssumptions Given, bool OwnFigure, DateTimeOffset UpdatedAt);

/// <summary>What the user's own extractors bring up: units an hour for each head.</summary>
public sealed record PiUsualYield(double PerHeadHour, bool FromColonies);

/// <summary>
/// The colony templates the user keeps, in the shared database, and the way to and from the folder the
/// game keeps its own in.
///
/// <para>⚠️ Kept as the game's own text, not as columns: what is copied back out is then what came in.</para>
/// </summary>
public sealed class PiTemplateLibrary(IDbContextFactory<AppDbContext> dbFactory, PiService pi)
{
    public async Task<IReadOnlyList<PiLibraryTemplate>> ListAsync(CancellationToken ct = default)
    {
        var sd    = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        var usual = await UsualYieldAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.PiTemplates.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct).ConfigureAwait(false);

        var list = new List<PiLibraryTemplate>();
        foreach (var r in rows)
        {
            PiTemplate template;
            try { template = PiTemplateText.Read(r.Text, sd) with { Name = r.Name }; }
            // Was read once, so only something the SDE has since lost can do this: shown without its structures.
            catch (PiTemplateException) { template = new PiTemplate { Name = r.Name }; }
            list.Add(new(r.Id, template, new(r.UnitsPerHeadHour ?? usual.PerHeadHour, r.ProgramHours), r.UnitsPerHeadHour is not null, r.UpdatedAt));
        }
        return [.. list.OrderBy(t => t.Template.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Id)];
    }

    /// <summary>Keeps a template: a new one, or in place of the one it was made from.</summary>
    /// <param name="unitsPerHeadHour">Null to go by the usual yield.</param>
    /// <returns>Its id.</returns>
    public async Task<int> SaveAsync(int? id, PiTemplate template, double? unitsPerHeadHour, double programHours, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = id is { } known ? await db.PiTemplates.FirstOrDefaultAsync(t => t.Id == known, ct).ConfigureAwait(false) : null;
        if (row is null) db.PiTemplates.Add(row = new PiSavedTemplate { CreatedAt = AppClock.UtcNow });
        row.Name             = PiTemplateText.CleanName(template.Name);
        row.Text             = PiTemplateText.Write(template);
        row.UnitsPerHeadHour = unitsPerHeadHour;
        row.ProgramHours     = Math.Clamp(programHours, PiTemplateAssumptions.LeastProgramHours, PiTemplateAssumptions.MostProgramHours);
        row.UpdatedAt        = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return row.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.PiTemplates.Where(t => t.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    /// <summary>What the figures are worked out with: prices of everything planets make, and the usual
    /// customs rate, as a template stands on no planet yet.</summary>
    public async Task<PiTemplateFigures.Setting> SettingAsync(CancellationToken ct = default)
    {
        var sd = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var prices = await TypeValuation.PricesAsync(db, [.. sd.Commodities.Keys], ct).ConfigureAwait(false);
        return new(sd, prices, new PiChargeRate(pi.Tax.DefaultRate(PiChargeKind.CustomsOffice), PiChargeKind.CustomsOffice), AppClock.UtcNow);
    }

    /// <summary>What each head of the user's own extractors brings up in an hour, on average over their
    /// programs, those that have stopped as well.</summary>
    public async Task<PiUsualYield> UsualYieldAsync(CancellationToken ct = default)
    {
        var sd  = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ids = await PiCharacters.IdsAsync(db, ct).ConfigureAwait(false);
        if (ids.Count == 0) return Fallback;
        var now      = AppClock.UtcNow;
        var programs = (await PiLayoutStore.LoadAsync(db, ids, ct).ConfigureAwait(false))
            .SelectMany(l => l.Pins).Where(p => p.Extractor is { HeadCount: > 0 })
            .Select(p => PiEngine.Program(p, sd, now)).Where(p => p.YieldKnown && p.PerDay > 0).ToList();
        return programs.Count == 0 ? Fallback
            : new(Math.Round(programs.Sum(p => p.PerDay) / 24 / programs.Sum(p => p.HeadCount)), FromColonies: true);
    }
    private static readonly PiUsualYield Fallback = new(PiTemplateAssumptions.FallbackUnitsPerHeadHour, false);

    /// <summary>A colony the user has, as a template named after what it makes and where.</summary>
    public async Task<PiTemplate?> FromColonyAsync(long characterId, int planetId, string name, CancellationToken ct = default)
    {
        var sd = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (await PiLayoutStore.LoadOneAsync(db, characterId, planetId, ct).ConfigureAwait(false) is not { } layout) return null;
        var radius = await db.SdeCelestials.AsNoTracking().Where(c => c.ItemId == planetId).Select(c => c.Radius).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return PiTemplates.From(layout, sd, radius is > 0 ? radius.Value : UsualRadius, PiTemplateText.CleanName(name));
    }
    /// <summary>For a planet the SDE has no size for, in metres.</summary>
    public const double UsualRadius = 3_000_000;

    /// <summary>A pasted text or a file as a template.</summary>
    /// <param name="fallbackName">For one that has no name in it, as a file is often named better.</param>
    /// <exception cref="PiTemplateException">It is none, or cannot be used; the message says why.</exception>
    public async Task<PiTemplate> ReadAsync(string text, string fallbackName, CancellationToken ct = default)
    {
        var template = PiTemplateText.Read(text, await pi.StaticDataAsync(ct).ConfigureAwait(false));
        return template.Name.Length > 0 ? template : template with { Name = PiTemplateText.CleanName(fallbackName) };
    }

    /// <summary>Where the game keeps the templates saved in it, beside its logs; null when it is not there.</summary>
    public static string? GameFolder() => MonitoringSettings.EveDocuments("PlanetaryInteractionTemplates");

    /// <summary>A template's name as a file's, without what a file cannot be called.</summary>
    public static string FileName(PiTemplate template)
    {
        var name = string.Concat(template.Name.Select(c => "<>:\"/\\|?*".Contains(c) || char.IsControl(c) ? '_' : c)).Trim(' ', '.');
        return (name.Length == 0 ? "Template" : name) + ".json";
    }
}
