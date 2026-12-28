using EveConsole.Services;

namespace EveConsole.Tests.Services;

public class TranscriptionTests
{
    /// <summary>Asked for JSON, servers answer in JSON, or with the words alone.</summary>
    [Theory]
    [InlineData("""{"text":"warp to me"}""", "warp to me")]
    [InlineData("""{"text":"warp to me","duration":1.2}""", "warp to me")]
    [InlineData("warp to me", "warp to me")]
    [InlineData("42", "42")]
    [InlineData("""{"text":null}""", """{"text":null}""")]
    [InlineData("", "")]
    public void The_words_are_read_from_any_answer(string body, string words) => Assert.Equal(words, OpenAiWhisperService.Words(body));
}
