using System.Text;
using EveConsole.Models;
using EveConsole.Services;
using Xunit;

namespace EveConsole.Tests.Services;

public class AlarmSendTests
{
    [Theory]
    [InlineData("", "https://ntfy.sh")]
    [InlineData(" ntfy.example.com/ ", "https://ntfy.example.com")]
    [InlineData("http://192.0.2.7:8080", "http://192.0.2.7:8080")]
    [InlineData("https://ntfy.example.com/my-topic", null)]
    [InlineData("https://me:word@ntfy.example.com", null)]
    [InlineData("ftp://ntfy.example.com", null)]
    [InlineData("not a server", null)]
    public void AServerAsTyped(string typed, string? kept) => Assert.Equal(kept, NtfyService.ReadServer(typed));

    [Fact]
    public void ANewTopicIsLongAndNeverTheSame()
    {
        var made = Enumerable.Range(0, 50).Select(_ => NtfyService.NewTopic()).ToList();
        Assert.All(made, t => Assert.True(t.Length == 32 && NtfyService.IsTopic(t)));
        Assert.Equal(50, made.Distinct().Count());
        Assert.False(NtfyService.IsTopic("a topic"));
        Assert.False(NtfyService.IsTopic(""));
        Assert.False(NtfyService.IsTopic(new string('a', 65)));
    }

    [Fact]
    public void ThePhonesLink()
    {
        Assert.Equal("ntfy://ntfy.sh/abc", NtfyService.FollowLink(new NtfyTopic { Server = "https://ntfy.sh", Topic = "abc" }));
        Assert.Equal("ntfy://192.0.2.7:8080/abc?secure=false", NtfyService.FollowLink(new NtfyTopic { Server = "http://192.0.2.7:8080", Topic = "abc" }));
    }

    [Fact]
    public void AMessageIsCutToWhatAPhoneShows()
    {
        Assert.Equal("short", NtfyService.Fit("short"));
        foreach (var letter in new[] { "a", "ж", "主", "🚀" })
        {
            var cut = NtfyService.Fit(string.Concat(Enumerable.Repeat(letter, 5000)));
            Assert.InRange(Encoding.UTF8.GetByteCount(cut), NtfyService.MaxBytes - 4, NtfyService.MaxBytes);
            Assert.EndsWith(letter + "…", cut, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DiscordShowsWhatWasSaid()
    {
        Assert.Equal(@"\*bold\* \<@123\> \_x\_ \[a\](https://example.com/a_b_c)", AlarmPoster.Plain("*bold* <@123> _x_ [a](https://example.com/a_b_c)"));
        Assert.Equal("Plain words, 12.5 m³.", AlarmPoster.Plain("Plain words, 12.5 m³."));
    }

    private static AlarmPost Post(string title, string body) => new("ntfy", "1", title, body, 3, TimeSpan.Zero);

    [Fact]
    public void SeveralGoTogether()
    {
        Assert.Equal(("T", "B"), AlarmPoster.Together("Alarm", [Post("T", "B")]));
        Assert.Equal(("Alarm (2)", "one\n\nOther\ntwo"), AlarmPoster.Together("Alarm", [Post("Alarm", "one"), Post("Other", "two")]));
        var (_, many) = AlarmPoster.Together("Alarm", [.. Enumerable.Range(1, 12).Select(i => Post("Alarm", $"n{i}"))]);
        Assert.DoesNotContain("n2\n", many, StringComparison.Ordinal);
        Assert.EndsWith("n11\n\nn12", many, StringComparison.Ordinal);
        Assert.StartsWith(string.Format(EveConsole.Localization.AlarmsText.SendEarlier, 2), many, StringComparison.Ordinal);
    }

    [Fact]
    public void AnImportedAlarmFindsItsDestinationByName()
    {
        AlarmDestination[] here = [new("ntfy", "7", "Phone", "ntfy: Phone"), new("discord", "3", "Phone", "Discord: Phone")];
        string Moved(string json) => AlarmPoster.ReadConfig(AlarmPoster.ForImport(json, here)).Id;
        Assert.Equal("7", Moved("""{"service":"ntfy","destination":"3","destination_name":"Phone"}"""));
        Assert.Equal("3", Moved("""{"service":"discord","destination":"3","destination_name":"Phone"}"""));
        Assert.Equal("", Moved("""{"service":"ntfy","destination":"7","destination_name":"Another"}"""));
        Assert.Equal("""{"priority":4}""", AlarmPoster.ForImport("""{"priority":4}""", here));
    }
}
