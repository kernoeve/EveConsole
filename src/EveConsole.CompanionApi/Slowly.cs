using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>
/// Something that is seconds of hard work for the PC: done once for everybody who asks, and carried on with when the phone has long been
/// answered. The first of it is worth a moment's wait; after that the last there is is shown while a newer one is made.
/// </summary>
/// <param name="what">For the Error Log.</param>
internal sealed class Slowly<T>(TimeSpan life, string what, AppErrorLogger errors) where T : class
{
    private const int MostKept = 8;
    private static readonly TimeSpan AfterFailure = TimeSpan.FromMinutes(1), JustMade = TimeSpan.FromSeconds(10);

    private sealed class One
    {
        public T? Value;
        public DateTimeOffset At, FailedAt;
        public Task? Making;
        public bool IsMaking => Making is { IsCompleted: false };
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, One> _all = new(StringComparer.Ordinal);

    /// <summary>Null when there is none yet, or it could not be made, which is then in the Error Log.</summary>
    /// <param name="which">Which of them: each is kept by itself.</param>
    /// <param name="fresh">Asked for by hand; one made only just now will do all the same.</param>
    public async Task<(T? Value, DateTimeOffset At, bool IsMaking)> GetAsync(string which, Func<Task<T>> make, bool fresh, TimeSpan wait, CancellationToken ct)
    {
        One one;
        lock (_gate)
        {
            if (!_all.TryGetValue(which, out one!)) _all[which] = one = Another();
            var now    = AppClock.UtcNow;
            var isOld  = one.Value is null || now - one.At > (fresh ? JustMade : life);
            // One that fails over and over is not tried on every question of a phone that shows the last one meanwhile.
            var failed = one.Value is not null && !fresh && now - one.FailedAt < AfterFailure;
            if (isOld && !failed && !one.IsMaking) one.Making = Task.Run(() => MakeAsync(one, make), CancellationToken.None);
        }
        if (one.Value is null && one.Making is { } first) await Task.WhenAny(first, Task.Delay(wait, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        lock (_gate) return (one.Value, one.Value is null ? AppClock.UtcNow : one.At, one.IsMaking);
    }

    private One Another()
    {
        if (_all.Count >= MostKept && _all.Where(o => !o.Value.IsMaking).OrderBy(o => o.Value.At).Select(o => o.Key).FirstOrDefault() is { } oldest) _all.Remove(oldest);
        return new();
    }

    private async Task MakeAsync(One one, Func<Task<T>> make)
    {
        try
        {
            var made = await make().ConfigureAwait(false);
            lock (_gate) (one.Value, one.At) = (made, AppClock.UtcNow);
        }
        catch (Exception ex)
        {
            errors.Log("CompanionServer", $"{what}, for a phone", ex);
            lock (_gate) one.FailedAt = AppClock.UtcNow;
        }
    }
}
