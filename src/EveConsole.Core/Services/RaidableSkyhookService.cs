using System.Net.Http.Json;
using System.Text.Json.Serialization;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A skyhook and the time it can be raided in. Names English, as the SDE has them; <see cref="PlanetName"/> is "" for a
/// planet the SDE does not list.</summary>
public sealed record RaidableSkyhook(
    long           PlanetId,
    string         PlanetName,
    int            SystemId,
    string         SystemName,
    int            RegionId,
    DateTimeOffset Start,
    DateTimeOffset End)
{
    public bool IsOpen(DateTimeOffset now) => Start <= now && now < End;
}

/// <param name="Skyhooks">As last read, the soonest to close first. Some may have ended since.</param>
/// <param name="ReadAt">When that was; null when the list has never been read.</param>
/// <param name="Failed">The last try got no answer, so <paramref name="Skyhooks"/> is older than it should be.</param>
public sealed record RaidableSkyhookList(IReadOnlyList<RaidableSkyhook> Skyhooks, DateTimeOffset? ReadAt, bool Failed)
{
    public static readonly RaidableSkyhookList Empty = new([], null, false);

    /// <summary>Those open or still to open.</summary>
    public IEnumerable<RaidableSkyhook> Current(DateTimeOffset now) => Skyhooks.Where(s => s.End > now);

    /// <summary>The next moment one opens or ends, null when none will.</summary>
    public DateTimeOffset? NextChange(DateTimeOffset now) =>
        Skyhooks.SelectMany(s => new[] { s.Start, s.End }).Where(t => t > now).Select(t => (DateTimeOffset?)t).Min();
}

/// <summary>
/// The skyhooks that can be raided now or soon, from ESI's public /skyhooks/raidable. The list has no owner and says nothing about
/// what is in one. Read at most every five minutes, which is how often ESI refreshes it, and never stored. The map tool asks while
/// something on screen shows it.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gate lives until the process exits.")]
public sealed class RaidableSkyhookService(
    IHttpClientFactory              httpFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    AppErrorLogger?                 errors = null)
{
    private const string Url = "https://esi.evetech.net/skyhooks/raidable";
    private const string CompatibilityDate = "2026-11-19";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);

    private sealed class ListDto
    {
        [JsonPropertyName("skyhooks")] public List<SkyhookDto>? Skyhooks { get; set; }
    }

    private sealed class SkyhookDto
    {
        [JsonPropertyName("planet_id")]           public long       PlanetId { get; set; }
        [JsonPropertyName("solar_system_id")]     public int        SystemId { get; set; }
        [JsonPropertyName("theft_vulnerability")] public WindowDto? Window   { get; set; }
    }

    private sealed class WindowDto
    {
        [JsonPropertyName("start")] public DateTimeOffset Start { get; set; }
        [JsonPropertyName("end")]   public DateTimeOffset End   { get; set; }
    }

    private DateTimeOffset _due;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>What was last read, without reading.</summary>
    public RaidableSkyhookList Last { get; private set; } = RaidableSkyhookList.Empty;

    /// <summary>The list, read again when it is due. The last good one stands in when ESI fails, marked so.</summary>
    public async Task<RaidableSkyhookList> GetAsync(CancellationToken ct = default)
    {
        if (AppClock.UtcNow < _due) return Last;
        await _gate.WaitAsync(ct);
        try
        {
            if (AppClock.UtcNow < _due) return Last;

            using var client = httpFactory.CreateClient("esi-public");
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            request.Headers.Add("X-Compatibility-Date", CompatibilityDate);
            using var resp = await client.SendAsync(request, ct);
            if (!resp.IsSuccessStatusCode)
            {
                errors?.Log("Skyhooks", "read", $"skyhooks/raidable answered {(int)resp.StatusCode}"); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                return Fail();
            }
            var list = (await resp.Content.ReadFromJsonAsync<ListDto>(ct))?.Skyhooks ?? [];

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var systemIds = list.Select(s => s.SystemId).Distinct().ToList();
            var systems = await db.SdeSolarSystems.AsNoTracking().Where(s => systemIds.Contains(s.SolarSystemId))
                                  .Select(s => new { s.SolarSystemId, s.Name, s.RegionId }).ToDictionaryAsync(s => s.SolarSystemId, ct);
            var planetIds = list.Select(s => s.PlanetId).Distinct().ToList();
            var planets = await db.SdeCelestials.AsNoTracking().Where(c => planetIds.Contains(c.ItemId))
                                  .Select(c => new { c.ItemId, c.Name }).ToDictionaryAsync(c => c.ItemId, c => c.Name, ct);

            Last = new RaidableSkyhookList(
                [.. list.Where(s => s.Window is not null)
                    .DistinctBy(s => (s.PlanetId, s.Window!.Start))
                    .Select(s =>
                    {
                        systems.TryGetValue(s.SystemId, out var system);
                        return new RaidableSkyhook(s.PlanetId, planets.GetValueOrDefault(s.PlanetId, ""), s.SystemId, system?.Name ?? "",
                                                   system?.RegionId ?? 0, s.Window!.Start, s.Window.End);
                    })
                    .OrderBy(s => s.End).ThenBy(s => s.PlanetId)],
                AppClock.UtcNow, false);
            _due = AppClock.UtcNow + Fresh;
            return Last;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            errors?.Log("Skyhooks", "read", ex);
            return Fail();
        }
        finally { _gate.Release(); }
    }

    private RaidableSkyhookList Fail()
    {
        _due = AppClock.UtcNow + Retry;
        return Last = Last with { Failed = true };
    }
}
