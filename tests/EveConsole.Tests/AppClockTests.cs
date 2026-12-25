namespace EveConsole.Tests;

public class AppClockTests
{
    private sealed class Stopped(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), "test", "test");
    }

    [Fact]
    public void A_test_can_say_what_time_it_is()
    {
        var at = new DateTimeOffset(2026, 3, 1, 2, 30, 0, TimeSpan.Zero);
        using (AppClock.Use(new Stopped(at)))
        {
            Assert.Equal(at, AppClock.UtcNow);
            Assert.Equal((at.UtcDateTime, DateTimeKind.Utc), (AppClock.UtcDateTime, AppClock.UtcDateTime.Kind));
            Assert.Equal(TimeSpan.FromHours(-5), AppClock.Now.Offset);
            Assert.Equal((new DateTime(2026, 2, 28, 21, 30, 0), DateTimeKind.Local), (AppClock.LocalDateTime, AppClock.LocalDateTime.Kind));
            Assert.Equal(new DateTime(2026, 2, 28), AppClock.LocalToday);
        }
        Assert.InRange((DateTimeOffset.UtcNow - AppClock.UtcNow).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }
}
