using System.Text.Json;
using EveConsole.Api;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>Why the game didn't take a destination. <paramref name="NeedsSignIn"/>: the character hasn't given the permission, and signing
/// in again does. Otherwise <paramref name="Detail"/> says why, in ESI's words.</summary>
public sealed record AutopilotProblem(bool NeedsSignIn, string Detail);

/// <summary>What came of it for one character: null when it went through.</summary>
public sealed record AutopilotOutcome(CharacterPlace Character, AutopilotProblem? Problem);

/// <summary>
/// Tells a character's game client something: a destination, or an item to show in its market window. The one place that knows who is
/// logged in and how the game is told. The map's menu, the Route Planner, Market Orders and the assistant all go through here.
///
/// <para>Only the waypoints are sent. The game picks the gates between them by its own route settings, and knows nothing of the avoid
/// list, bridges or wormholes here.</para>
/// </summary>
/// <param name="post">Signs and sends one request for a character. Null where there is no ESI.</param>
public sealed class Autopilot(
    IDbContextFactory<AppDbContext> dbFactory, CharacterWhereabouts whereabouts, AppErrorLogger errors,
    Func<string, long, CancellationToken, Task<EsiClient.RawResult>>? post)
{
    private const string Endpoint       = "https://esi.evetech.net/ui/autopilot/waypoint/";
    private const string MarketEndpoint = "https://esi.evetech.net/ui/openwindow/marketdetails/";
    public const string Scope       = "esi-ui.write_waypoint.v1";
    public const string WindowScope = "esi-ui.open_window.v1";

    public Autopilot(IDbContextFactory<AppDbContext> dbFactory, CharacterWhereabouts whereabouts, AppErrorLogger errors, EsiClient esi)
        : this(dbFactory, whereabouts, errors, (url, id, ct) => esi.RequestRawAsync(HttpMethod.Post, url, null, id, ct)) { }

    /// <summary>The user's characters, by name.</summary>
    public async Task<List<CharacterPlace>> CharactersAsync(CancellationToken ct = default) =>
        [.. (await whereabouts.AllAsync(ct).ConfigureAwait(false)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Those logged in, by name. Read about once a minute, so one who has just logged out can still be here.</summary>
    public async Task<List<CharacterPlace>> OnlineAsync(CancellationToken ct = default) =>
        [.. (await CharactersAsync(ct).ConfigureAwait(false)).Where(c => c.Online)];

    /// <summary>Sets a system as the destination of each character, or adds it to the end of their route. One failing doesn't stop the others.</summary>
    public async Task<List<AutopilotOutcome>> SetAsync(IReadOnlyList<CharacterPlace> characters, int systemId, bool addToRoute, CancellationToken ct = default)
    {
        var outcomes = new List<AutopilotOutcome>();
        foreach (var c in characters)
            outcomes.Add(new(c, await SendAsync(c.Id, [systemId], addToRoute, [], ct).ConfigureAwait(false)));
        return outcomes;
    }

    /// <summary>
    /// Sends waypoints for one character, who must be logged in for the game to take them. Null when all went through.
    /// </summary>
    /// <param name="steps">The systems the game will now fly through, for the intel alarms to watch ahead; empty where that isn't known.
    /// The route kept from before is dropped either way, unless this only adds to it.</param>
    public async Task<AutopilotProblem?> SendAsync(long characterId, IReadOnlyList<long> waypoints, bool addToRoute, IReadOnlyList<int> steps,
                                                   CancellationToken ct = default)
    {
        if (post is null) return new(false, CommonText.EsiNotAvailable);
        if (await LacksPermissionAsync(characterId, Scope, ct).ConfigureAwait(false)) return new(true, "");

        AutopilotProblem? problem = null;
        var sent = 0;
        foreach (var id in waypoints)
        {
            var clear = !addToRoute && sent == 0;
            var r = await post($"{Endpoint}?destination_id={id}&add_to_beginning=false&clear_other_waypoints={(clear ? "true" : "false")}",
                               characterId, ct).ConfigureAwait(false);
            if (!r.IsSuccess) { problem = Read(r); break; }
            sent++;
        }

        // The first waypoint replaced the route in the game, so the one kept here is no longer flown, even where a later waypoint failed.
        // The game has taken it whatever happens here: a failure to store it isn't the sending failing.
        if (!addToRoute && sent > 0)
            try { await Intel.CharacterRouteStore.SaveAsync(dbFactory, characterId, problem is null ? steps : [], AppClock.UtcNow, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Log(nameof(Autopilot), "keeping the route sent", ex); }
        return problem;
    }

    /// <summary>Shows an item in the market window of a character's game, who must be logged in for it to appear. Null when it went through.</summary>
    public async Task<AutopilotProblem?> OpenMarketAsync(long characterId, int typeId, CancellationToken ct = default)
    {
        if (post is null) return new(false, CommonText.EsiNotAvailable);
        if (await LacksPermissionAsync(characterId, WindowScope, ct).ConfigureAwait(false)) return new(true, "");
        var r = await post($"{MarketEndpoint}?type_id={typeId}", characterId, ct).ConfigureAwait(false);
        return r.IsSuccess ? null : Read(r);
    }

    private async Task<bool> LacksPermissionAsync(long characterId, string scope, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var character = await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == characterId, ct).ConfigureAwait(false);
        // One added before the permissions were kept has none listed: ESI's answer then says.
        return character is not null && (character.TokenError.Length > 0 || (character.GrantedScopes.Length > 0 && !character.HasScope(scope)));
    }

    /// <summary>ESI answers {"error":"…"}: what is in it is shown, not the braces.</summary>
    private static AutopilotProblem Read(EsiClient.RawResult r)
    {
        if (r.StatusCode is 401 or 403) return new(true, "");
        var said = (r.Error ?? "").Trim();
        try
        {
            using var json = JsonDocument.Parse(said);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("error", out var e)) said = e.ToString();
        }
        catch (JsonException) { /* plain words already */ }
        if (said.Length > 200) said = said[..200] + "…";
        return new(false, r.StatusCode == 0 ? said : $"{r.StatusCode} {said}".Trim());
    }
}
