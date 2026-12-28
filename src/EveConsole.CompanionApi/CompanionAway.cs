using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Services.Online;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Companion;

public enum AwayState
{
    Off,
    /// <summary>Nobody has said yet, or whoever did is gone: no EVE Console on this database is doing the background work.</summary>
    Unknown,
    Connecting, Connected,
    /// <summary>Nobody is signed in to that server.</summary>
    NotSignedIn,
    /// <summary>It is one that does not connect phones.</summary>
    NotOffered,
    NotAllowed,
    /// <summary>As much as may go through it in a day has.</summary>
    UsedUp,
    /// <summary>This computer's clock is minutes off, and what it signs then counts for nothing.</summary>
    WrongClock,
    Unreachable,
}

/// <summary>
/// Whether phones reach this EVE Console from anywhere, and through which server. Off until it is turned on.
///
/// <para>⚠️ The database's and not this PC's: whichever of its EVE Consoles does the background work is the one that answers, and that
/// moves from one PC to another (<see cref="CompanionRelay"/>).</para>
/// </summary>
public sealed class CompanionAway
{
    private const string ServerPref = "companion.away", StatePref = "companion.away.state";
    private const string Changing = """{"Kind":"companion-away"}""";
    /// <summary>Heard of at once where a signal gets there; this is for where one did not.</summary>
    private static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(10);
    /// <summary>How often the one that answers says it still does, and when it is taken not to.</summary>
    internal static readonly TimeSpan SayEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(12);

    private sealed record Said(AwayState State, string Pc, DateTimeOffset At);

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AppPreferencesService _prefs;
    private readonly CompanionIdentity _identity;
    private readonly ClientSignals _signals;
    private readonly AppErrorLogger _errors;
    private volatile Tuple<string?, DateTimeOffset>? _known;

    public CompanionAway(IDbContextFactory<AppDbContext> dbFactory, AppPreferencesService prefs, CompanionIdentity identity, ClientSignals signals, AppErrorLogger errors)
    {
        (_dbFactory, _prefs, _identity, _signals, _errors) = (dbFactory, prefs, identity, signals, errors);
        signals.Received += payload =>
        {
            if (payload != Changing) return;
            _known = null;
            Changed?.Invoke();
        };
    }

    /// <summary>It was turned on or off, or goes through another server, said here or on another PC. On whichever thread heard of it.</summary>
    public event Action? Changed;

    /// <summary>The address of the server phones reach this EVE Console through, or null when that is off.</summary>
    public async Task<string?> ServerAsync(CancellationToken ct = default)
    {
        if (_known is { } known && AppClock.UtcNow - known.Item2 < KeepFor) return known.Item1;
        var saved = await ReadAsync(ServerPref, ct).ConfigureAwait(false);
        var server = string.IsNullOrEmpty(saved) ? null : saved;
        _known = Tuple.Create(server, AppClock.UtcNow);
        return server;
    }

    public async Task SetServerAsync(string? address, CancellationToken ct = default)
    {
        await _prefs.SetAsync(ServerPref, address).ConfigureAwait(false);
        await _prefs.SetAsync(StatePref, null).ConfigureAwait(false);
        await _signals.PublishAsync(Changing, ct).ConfigureAwait(false);
    }

    /// <summary>How it goes, wherever it is done, and on which PC that is.</summary>
    public async Task<(AwayState State, string Pc)> StateAsync(CancellationToken ct = default)
    {
        if (await ServerAsync(ct).ConfigureAwait(false) is null) return (AwayState.Off, "");
        var text = await ReadAsync(StatePref, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(text)) return (AwayState.Unknown, "");
        try { return JsonSerializer.Deserialize<Said>(text) is { } said && AppClock.UtcNow - said.At < StaleAfter ? (said.State, said.Pc) : (AwayState.Unknown, ""); }
        catch (JsonException ex) { _errors.Log(nameof(CompanionAway), "read the state", ex); return (AwayState.Unknown, ""); }
    }

    internal Task SayAsync(AwayState state) => _prefs.SetAsync(StatePref, JsonSerializer.Serialize(new Said(state, Environment.MachineName, AppClock.UtcNow)));

    private async Task<string?> ReadAsync(string key, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.AppPreferences.AsNoTracking().Where(p => p.Key == key).Select(p => p.Value).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    // ── What lets a phone get as far as here ─────────────────────────────────

    /// <summary>
    /// The way in for one phone, or null when this is off. ⚠️ Given only to a phone that has proved who it is. It opens nothing by itself:
    /// the server lets through whoever has the word, and what is behind it asks for the phone's signature all the same.
    /// </summary>
    internal async Task<AwayWay?> WayAsync(string deviceId, CancellationToken ct) =>
        await ServerAsync(ct).ConfigureAwait(false) is { } server ? new(server, Base64Url.EncodeToString(Word(await SecretAsync(ct).ConfigureAwait(false), deviceId))) : null;

    /// <summary>What the server is told of each phone: enough to know its word by, and not the word.</summary>
    internal async Task<IReadOnlyList<string>> HashesAsync(IEnumerable<string> deviceIds, CancellationToken ct)
    {
        var secret = await SecretAsync(ct).ConfigureAwait(false);
        return [.. deviceIds.Select(id => Base64Url.EncodeToString(SHA256.HashData(Word(secret, id)).AsSpan(0, 16)))];
    }

    private Task<byte[]> SecretAsync(CancellationToken ct) => _identity.SecretAsync("away-1", ct);
    private static byte[] Word(byte[] secret, string deviceId) => HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(deviceId));
}
