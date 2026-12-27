using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The industry jobs of the user's characters and corporations: the running ones by when they end, and what was delivered lately.</summary>
public sealed class JobsScreen(IndustryJobBrowser jobs) : ICompanionScreen
{
    private const int DeliveredDays = 14;

    public string Id   => "jobs";
    public string Name => ShellText.NavIndustryJobs;
    public string Icon => "factory";
    public string Heading => ShellText.NavGroupIndustry;
    public string? Short => IndustryText.TabJobs;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var delivered = ask.Show == "delivered";
        var found = await FindAsync(delivered, ct).ConfigureAwait(false);
        if (await NamedAsync(found, ct).ConfigureAwait(false)) found = await FindAsync(delivered, ct).ConfigureAwait(false);

        var ordered = delivered ? found.OrderByDescending(j => j.At("Completed")).ToList() : [.. found.OrderBy(j => j.IsReady ? 0 : 1).ThenBy(j => j.At("End Date"))];
        var ready   = found.Count(j => j.IsReady);
        return Say.Listed(new(AppClock.UtcNow, [], Show: delivered ? "delivered" : "running", Find: "here", Empty: PhoneText.JobsNone,
            Note: delivered ? string.Format(PhoneText.LastDays, DeliveredDays) : ready > 0 ? string.Format(PhoneText.JobsReadyCount, ready) : null,
            Choices: [new("running", PhoneText.JobsRunning), new("delivered", IndustryText.JobStatusDelivered)]), ordered, Row);
    }

    private async Task<List<Job>> FindAsync(bool delivered, CancellationToken ct)
    {
        var found = new List<Job>();
        foreach (var status in delivered ? ["delivered"] : (string[])["active", "paused", "ready"])
            found.AddRange((await jobs.FindAsync(new(null, status, null, delivered ? AppClock.UtcNow.AddDays(-DeliveredDays - 30) : null, null, null), ct).ConfigureAwait(false)).Select(j => new Job(j)));
        return delivered ? [.. found.Where(j => j.At("Completed") > AppClock.UtcNow.AddDays(-DeliveredDays))] : found;
    }

    /// <summary>Has names found for those the database has only a number for. True when there are any now.</summary>
    private async Task<bool> NamedAsync(List<Job> found, CancellationToken ct)
    {
        var numbers = found.SelectMany(j => new[] { j["Installer"], j["Product"] }).Select(n => long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0).Distinct().ToList();
        return numbers.Count > 0 && await jobs.EnsureNamesAsync(numbers, ct).ConfigureAwait(false);
    }

    private static ScreenRow Row(Job j)
    {
        var makes    = j.Number("Product Type Id") > 0;
        var item     = makes ? SdeNames.Type(j.Number("Product Type Id"), j["Product"]) : SdeNames.Type(j.Number("Blueprint Type Id"), j["Blueprint"]);
        var activity = IndustryJobWords.Activity(j["Activity"]);
        var status   = j.IsReady ? IndustryText.JobStatusReady : IndustryJobWords.Status(j.Status);
        var place    = SdeNames.Location(j.Number("Facility Id"), j["Facility"]);
        var ends     = j.At("End Date");
        var running  = j.Status == "active" && !j.IsReady;
        return new(item, Say.Lines(Say.Dots(activity, string.Format(IndustryText.FmtRuns, j.Number("Runs").ToString("N0"))), j["Installer"], place),
            Value: running ? null : status, Under: running ? Say.When(ends) : j.Status == "delivered" ? Say.When(j.At("Completed")) : null,
            Tone: j.IsReady ? "good" : j.Status == "paused" ? "warn" : null,
            Picture: Picture(j, makes), From: running ? j.At("Start Date") : null, Until: running ? ends : null, Passed: running ? IndustryText.JobStatusReady : null,
            More: Say.Filled(Say.Facts("",
                (IndustryText.Status, status), (IndustryText.Activity, activity), (IndustryText.Runs, j.Number("Runs").ToString("N0")),
                (IndustryText.ColItemsProduced, j.Number("Items Produced") is > 0 and var units ? units.ToString("N0") : null),
                (IndustryText.Installer, j["Installer"]), (IndustryText.Owner, j["Owner"]), (IndustryText.ColFacility, place),
                (IndustryText.IndexColSystem, SdeNames.SolarSystem(j.Number("Solar System Id"), j["Solar System"])),
                (IndustryText.ColCreated, Say.When(j.At("Start Date"))), (IndustryText.ColCompleted, Say.When(j.At("Completed"))),
                (IndustryText.ColJobCost, j.Isk("Cost")), (IndustryText.ColBuildCost, j.Isk("Build Cost")), (IndustryText.ColMarketValue, j.Isk("Market Value")))));
    }

    /// <summary>A blueprint has pictures of its own, and no icon.</summary>
    private static string Picture(Job j, bool makes) => j.Number("Activity Id") switch
    {
        1 or 9 or 11 when makes => Say.Type(j.Number("Product Type Id")),
        5 or 8 when makes       => Say.Type(j.Number("Product Type Id"), PrintKind.Copy),
        _                       => Say.Type(j.Number("Blueprint Type Id"), j.Number("Blueprint Is Copy") == 1 ? PrintKind.Copy : PrintKind.Original),
    };

    /// <summary>A row of <see cref="IndustryJobBrowser"/>'s, by its column names. ⚠️ The two databases give the same column as different kinds.</summary>
    private sealed class Job(Dictionary<string, object?> row)
    {
        public string this[string column] => Convert.ToString(row.GetValueOrDefault(column), CultureInfo.InvariantCulture) ?? "";
        public string Status  => this["Status"].ToLowerInvariant();
        /// <summary>ESI says active until somebody looks at it in the game.</summary>
        public bool   IsReady => Status == "ready" || (Status == "active" && At("End Date") <= AppClock.UtcNow);

        public long Number(string column) => decimal.TryParse(this[column], NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? (long)n : 0;
        public string? Isk(string column) => double.TryParse(this[column], NumberStyles.Any, CultureInfo.InvariantCulture, out var n) && n > 0 ? IskText.Short(n) : null;
        public DateTimeOffset At(string column) => row.GetValueOrDefault(column) switch
        {
            DateTimeOffset at => at,
            DateTime at       => new DateTimeOffset(at.Kind == DateTimeKind.Local ? at.ToUniversalTime() : DateTime.SpecifyKind(at, DateTimeKind.Utc)),
            string text when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) => at,
            _ => default,
        };
    }
}
