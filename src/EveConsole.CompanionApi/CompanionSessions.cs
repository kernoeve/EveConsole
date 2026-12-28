using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>
/// The numbers given to phones to sign, and the sessions of those that signed. Only in memory: another process that takes
/// over knows none of them, and a phone then signs again without its owner noticing.
/// </summary>
internal sealed class CompanionSessions
{
    private static readonly TimeSpan ChallengeLife = TimeSpan.FromMinutes(1);
    /// <summary>From the last question asked in it.</summary>
    private static readonly TimeSpan SessionLife = TimeSpan.FromHours(1);
    /// <summary>⚠️ Anyone may ask for a number to sign, so they are not kept without end.</summary>
    private const int MostChallenges = 500;

    private readonly ConcurrentDictionary<string, (string Device, DateTimeOffset Until)> _challenges = new(StringComparer.Ordinal);
    /// <summary>With what each phone was told, as its session began, of how to get here from elsewhere.</summary>
    private readonly ConcurrentDictionary<string, ((string Device, string? Told) Who, DateTimeOffset Until)> _sessions = new(StringComparer.Ordinal);

    public string Challenge(string deviceId)
    {
        Clear(_challenges);
        if (_challenges.Count >= MostChallenges) _challenges.Clear();
        var challenge = Random();
        _challenges[challenge] = (deviceId, AppClock.UtcNow + ChallengeLife);
        return challenge;
    }

    /// <summary>Whether this phone was given that number to sign. Once: a signature is worth one session.</summary>
    public bool Take(string challenge, string deviceId) =>
        _challenges.TryRemove(challenge, out var given) && given.Device == deviceId && given.Until >= AppClock.UtcNow;

    public string Open(string deviceId, string? told)
    {
        Clear(_sessions);
        var token = Random();
        _sessions[Hash(token)] = ((deviceId, told), AppClock.UtcNow + SessionLife);
        return token;
    }

    /// <summary>Whose session it is, or null.</summary>
    public (string Device, string? Told)? Find(string token)
    {
        var hash = Hash(token);
        var now = AppClock.UtcNow;
        if (!_sessions.TryGetValue(hash, out var session) || session.Until < now) return null;
        _sessions[hash] = (session.Who, now + SessionLife);
        return session.Who;
    }

    public void End(string deviceId)
    {
        foreach (var (hash, session) in _sessions)
            if (session.Who.Device == deviceId) _sessions.TryRemove(hash, out _);
    }

    private static void Clear<T>(ConcurrentDictionary<string, (T Who, DateTimeOffset Until)> from)
    {
        var now = AppClock.UtcNow;
        foreach (var (key, value) in from)
            if (value.Until < now) from.TryRemove(key, out _);
    }

    private static string Random() => System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>So many in a minute from one place, and no more.</summary>
internal sealed class MinuteLimit(int most)
{
    private const int MostPlaces = 1000;
    private readonly Dictionary<string, Queue<DateTimeOffset>> _by = new(StringComparer.Ordinal);

    /// <summary>Whether there is room for one more, without taking it.</summary>
    public bool HasRoom(string place)
    {
        lock (_by) return Recent(place).Count < most;
    }

    public void Count(string place)
    {
        lock (_by)
        {
            if (_by.Count >= MostPlaces) _by.Clear();
            var recent = Recent(place);
            recent.Enqueue(AppClock.UtcNow);
            _by[place] = recent;
        }
    }

    /// <summary>Counted, and whether there was room for it.</summary>
    public bool Take(string place)
    {
        lock (_by)
        {
            if (Recent(place).Count >= most) return false;
            Count(place);
            return true;
        }
    }

    private Queue<DateTimeOffset> Recent(string place)
    {
        if (!_by.TryGetValue(place, out var recent)) return new();
        var since = AppClock.UtcNow.AddMinutes(-1);
        while (recent.TryPeek(out var oldest) && oldest <= since) recent.Dequeue();
        if (recent.Count == 0) _by.Remove(place);
        return recent;
    }
}

internal sealed class RefusedException(string error) : Exception(error);
