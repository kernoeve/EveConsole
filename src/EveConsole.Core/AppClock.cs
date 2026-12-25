namespace EveConsole;

/// <summary>
/// What time it is, for the whole app. Read it here and not from <c>DateTime</c> or <c>DateTimeOffset</c>:
/// a test can then say what time it is (<see cref="Use"/>) and ask what happens at midnight, a week later, or
/// a second after an order runs out.
///
/// <para>⚠️ In a query it goes to the database as this PC's time, once. <c>DateTime.UtcNow</c> inside one is
/// turned into the database's own clock instead, and written differently on each engine.</para>
/// </summary>
public static class AppClock
{
    private static volatile TimeProvider _time = TimeProvider.System;

    public static DateTimeOffset UtcNow => _time.GetUtcNow();

    /// <summary>This PC's own time, with its distance from UTC.</summary>
    public static DateTimeOffset Now => _time.GetLocalNow();

    public static DateTime UtcDateTime => _time.GetUtcNow().UtcDateTime;

    public static DateTime LocalDateTime => DateTime.SpecifyKind(_time.GetLocalNow().DateTime, DateTimeKind.Local);

    /// <summary>Today by this PC's clock, not EVE's.</summary>
    public static DateTime LocalToday => LocalDateTime.Date;

    /// <summary>For tests: everything reads this clock until the result is disposed.</summary>
    public static IDisposable Use(TimeProvider time)
    {
        var before = _time;
        _time = time;
        return new Restore(before);
    }

    private sealed class Restore(TimeProvider before) : IDisposable
    {
        public void Dispose() => _time = before;
    }
}
