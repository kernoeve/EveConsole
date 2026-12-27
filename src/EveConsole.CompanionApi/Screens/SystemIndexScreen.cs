using System.Globalization;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Companion;

/// <summary>What industry costs in the systems the PC's own tool lists, or in any other that is looked for.</summary>
public sealed class SystemIndexScreen(CostIndexHistoryService history, IDbContextFactory<AppDbContext> dbFactory) : ICompanionScreen
{
    private const int ChartDays = 90;
    private const string First = "manufacturing", Second = "reaction";

    public string Id   => "systemindex";
    public string Name => ShellText.NavSystemIndex;
    public string Icon => "gauge";
    public string Heading => ShellText.NavGroupIndustry;

    public static string Page(int system) => string.Create(CultureInfo.InvariantCulture, $"systemindex/{system}");

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ct).ConfigureAwait(false);

        var isLooking = ask.Find is { Length: > 1 };
        var systems   = isLooking ? await SystemIndexReport.SearchAsync(dbFactory, ask.Find!, ct).ConfigureAwait(false) : await SystemIndexReport.LookUpAsync(dbFactory, SystemIndexReport.Listed(), ct).ConfigureAwait(false);
        var ids       = systems.ConvertAll(s => s.SystemId);
        var now       = await history.CurrentAsync(ids, ct).ConfigureAwait(false);
        string? Index(int system, string activity) => now.TryGetValue((system, activity), out var v) ? SystemIndexReport.Pct(v) : null;
        return Say.Listed(new(AppClock.UtcNow, [], Find: "pc", Empty: isLooking ? PhoneText.MapNoSystem : PhoneText.IndexHello), systems,
            s => new(s.Name, s.Region, Index(s.SystemId, First), Index(s.SystemId, Second) is { } reaction ? $"{SystemIndexReport.ActivityName(Second)} {reaction}" : null, Opens: Page(s.SystemId)));
    }

    private async Task<ScreenReply> OneAsync(string page, CancellationToken ct)
    {
        if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || await SystemIndexReport.LookUpAsync(dbFactory, [id], ct).ConfigureAwait(false) is not [var system]) throw new GoneException();
        var now   = await history.CurrentAsync([id], ct).ConfigureAwait(false);
        var daily = await history.DailyAsync([id], CostIndexHistoryService.Activities, ct).ConfigureAwait(false);

        ScreenRow Row(string activity)
        {
            var index = now.GetValueOrDefault((id, activity));
            var week  = SystemIndexReport.WeekChange(daily.GetValueOrDefault((id, activity)), index);
            return new(SystemIndexReport.ActivityName(activity), week is { } moved ? string.Format(PhoneText.IndexWeek, moved.ToString("+0.00;-0.00;0.00", CultureInfo.CurrentCulture)) : null, SystemIndexReport.Pct(index));
        }
        return new(AppClock.UtcNow, Say.Filled(
        [
            new("", [.. CostIndexHistoryService.Activities.Where(a => now.ContainsKey((id, a))).Select(Row)]),
            Chart([First, Second]), Chart([.. CostIndexHistoryService.Activities.Except([First, Second])]),
            new("", [new(PhoneText.MapAboutSystem, Opens: MapScreen.Page(id))]),
        ]), Title: system.Name);

        // Two of them, for what is made and for the science: the one is often many times the other.
        ScreenSection? Chart(string[] activities)
        {
            var lines = activities.Where(a => daily.ContainsKey((id, a))).ToList();
            var days  = lines.SelectMany(a => daily[(id, a)].Keys).Distinct().Order().TakeLast(ChartDays).ToList();
            return days.Count < 2 ? null : new(PhoneText.IndexPercent, [], Chart: new([.. days.Select(d => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))],
                [.. lines.Select(a => new ChartLine(SystemIndexReport.ActivityName(a), [.. days.Select(d => daily[(id, a)].TryGetValue(d, out var v) ? v * 100 : (double?)null)]))]));
        }
    }
}
