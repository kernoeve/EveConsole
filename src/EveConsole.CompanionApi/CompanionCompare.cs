using System.Security.Cryptography;
using System.Text.Json;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>A phone that asks to be let in, for the user to compare the numbers.</summary>
public sealed record ComparingPhone(string Id, string Name, string Platform, string PublicKey, string Number)
{
    /// <summary>When it stops waiting. By the clock of the PC that heard of it, and a little early: a yes after that lets in a phone that has given up.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset Until { get; init; }
}

/// <summary>
/// Letting in a phone without a camera (<see cref="Comparison"/>). ⚠️ Two processes may be at it: the one the phone reached, and the one
/// whose window is open with its user in front of it. They talk over <see cref="ClientSignals"/>.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: nothing of it outlives the process.")]
public sealed class CompanionCompare
{
    private const string AskKind = "companion-compare", AnswerKind = "companion-compared";
    private sealed record Signal(string Kind, ComparingPhone? Phone = null, string? Id = null, string? DeviceId = null);

    /// <summary>⚠️ How many numbers there are for one code. Each is a chance in a million for somebody in between; without an end to them a
    /// computer would go on until one fits.</summary>
    private const int MostNumbers = 5;
    private static readonly TimeSpan Early = TimeSpan.FromSeconds(10), LookEvery = TimeSpan.FromSeconds(3);

    private sealed class Asking
    {
        /// <summary>The code it was asked under.</summary>
        public required string Offer { get; init; }
        /// <summary>The phone's place on the list from before, or null.</summary>
        public required string? Before { get; init; }
        public required string Id { get; init; }
        public required ComparingPhone Phone { get; init; }
        public required string ServerKey { get; init; }
        public string Number { get; } = Comparison.Random();
        public DateTimeOffset Until { get; } = AppClock.UtcNow + ComparePairing.Life;
        public bool IsTold { get; set; }
        /// <summary>The phone's id on the list, or null when it was not let in.</summary>
        public TaskCompletionSource<string?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ClientSignals    _signals;
    private readonly CompanionDevices _devices;
    private readonly Lock _gate = new();
    private Asking? _asking;
    private (string Offer, int Numbers) _told = ("", 0);

    public CompanionCompare(ClientSignals signals, CompanionDevices devices)
    {
        (_signals, _devices) = (signals, devices);
        signals.Received += Signalled;
    }

    // ── The phone's side of it ───────────────────────────────────────────────

    internal async Task<CompareOffer> StartAsync(string serverKey, string name, string platform, byte[] publicKey, CancellationToken ct)
    {
        // Only while a window somewhere is open for it: at any other time nobody would be there to say yes, and nobody should be asked.
        if (await _devices.OfferedAsync(ct).ConfigureAwait(false) is not { } offer) throw new RefusedException(CompanionErrors.BadCode);
        var id    = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var key   = Convert.ToBase64String(publicKey);
        var asking = new Asking { Id = id, Offer = offer, Before = (await _devices.FindByKeyAsync(key, ct).ConfigureAwait(false))?.Id, ServerKey = serverKey, Phone = new(id, name, platform, key, "") };
        lock (_gate)
        {
            // ⚠️ One at a time: another that came in between would change the number under the user's finger. The same phone may start over, and
            // one that never went on to its number keeps nobody out.
            if (_asking is { IsTold: true, Answer.Task.IsCompleted: false } other && other.Until > AppClock.UtcNow && other.Phone.PublicKey != key) throw new RefusedException(CompanionErrors.TooMany);
            _asking?.Answer.TrySetResult(null);
            _asking = asking;
        }
        return new(id, Comparison.Promise(serverKey, key, asking.Number));
    }

    internal async Task<CompareNumber> NumberAsync(CompareNumber phone, CancellationToken ct)
    {
        Asking asking;
        lock (_gate)
        {
            asking = Of(phone.Id);
            // Once: with a second try the phone's side could look for one that fits.
            if (asking.IsTold) throw new RefusedException(CompanionErrors.BadCode);
            asking.IsTold = true;
            if (_told.Offer != asking.Offer) _told = (asking.Offer, 0);
            // As with no code at all, which is what the phone says then: another has to be put on the screen.
            if (++_told.Numbers > MostNumbers) throw new RefusedException(CompanionErrors.BadCode);
        }
        var shown = asking.Phone with { Number = Comparison.Number(asking.ServerKey, asking.Phone.PublicKey, phone.Number, asking.Number) };
        await _signals.PublishAsync(JsonSerializer.Serialize(new Signal(AskKind, Phone: shown)), ct).ConfigureAwait(false);
        return new(asking.Id, asking.Number);
    }

    /// <summary>The phone's id on the list, once the user has said yes.</summary>
    internal async Task<string> WaitAsync(string id, CancellationToken ct)
    {
        Asking asking;
        lock (_gate) asking = Of(id);
        while (true)
        {
            var left = asking.Until - AppClock.UtcNow;
            if (left > TimeSpan.Zero)
                try { return await asking.Answer.Task.WaitAsync(left < LookEvery ? left : LookEvery, ct).ConfigureAwait(false) ?? throw new RefusedException(CompanionErrors.BadCode); }
                catch (TimeoutException) { /* NOSONAR - looked for below */ }
            // ⚠️ A signal from another PC can be lost, and the list is what counts: no phone is on it that was told no.
            if (await _devices.FindByKeyAsync(asking.Phone.PublicKey, ct).ConfigureAwait(false) is { } device && device.Id != asking.Before) return device.Id;
            if (left <= TimeSpan.Zero) throw new RefusedException(CompanionErrors.BadCode);
        }
    }

    private Asking Of(string id) => _asking is { } a && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(a.Id), System.Text.Encoding.UTF8.GetBytes(id))
        ? a : throw new RefusedException(CompanionErrors.BadCode);

    // ── The user's side ──────────────────────────────────────────────────────

    /// <summary>A phone shows this number now, and waits. On whichever thread heard of it.</summary>
    public event Action<ComparingPhone>? Asked;

    /// <param name="secret">Of the code on screen, which this uses up; null when the numbers were not the same.</param>
    public async Task<bool> AnswerAsync(ComparingPhone phone, string? secret, CancellationToken ct = default)
    {
        var device = secret is null || phone.Until < AppClock.UtcNow ? null
            : await _devices.LetInAsync(secret, phone.Name, phone.Platform, Convert.FromBase64String(phone.PublicKey), ct).ConfigureAwait(false);
        await _signals.PublishAsync(JsonSerializer.Serialize(new Signal(AnswerKind, Id: phone.Id, DeviceId: device?.Id)), ct).ConfigureAwait(false);
        return device is not null;
    }

    private void Signalled(string payload)
    {
        if (!payload.Contains(AskKind, StringComparison.Ordinal)) return;   // "companion-compared" begins the same
        Signal? s;
        try { s = JsonSerializer.Deserialize<Signal>(payload); }
        catch (JsonException) { return; }   // NOSONAR - some other signal with that word in it
        if (s is { Kind: AskKind, Phone: { } phone }) Asked?.Invoke(phone with { Until = AppClock.UtcNow + ComparePairing.Life - Early });
        else if (s is { Kind: AnswerKind })
            lock (_gate) if (_asking?.Id == s.Id) _asking?.Answer.TrySetResult(s.DeviceId);
    }
}
