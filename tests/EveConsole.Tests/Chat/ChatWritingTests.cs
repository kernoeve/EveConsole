using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.ViewModels;

namespace EveConsole.Tests.Chat;

/// <summary>What helps with writing a message: emojis by their codes, files that go along, and a message changed where it stands.</summary>
public class ChatWritingTests
{
    [Theory]
    [InlineData("tada", "🎉")]
    [InlineData("eyes", "👀")]
    [InlineData("white_check_mark", "✅")]
    [InlineData("no such thing", null)]
    public void AnEmojiHasItsCode(string code, string? emoji) => Assert.Equal(emoji, EmojiCodes.Of(code));

    [Fact]
    public void EveryCodeShownFindsItsEmojiAgain()
    {
        var found = "abcdefghijklmnopqrstuvwxyz".SelectMany(c => EmojiCodes.Beginning(c.ToString(), 10_000)).ToList();
        Assert.True(found.Count > 200, $"only {found.Count}");
        Assert.All(found, f => Assert.Equal(f.Emoji, EmojiCodes.Of(f.Code)));
    }

    [Theory]
    [InlineData("so :tad", "tad")]
    [InlineData(":tad", "tad")]
    [InlineData("at 19:00", null)]      // A time.
    [InlineData("see https://x", null)]
    [InlineData("so : tad", null)]
    public void ACodeIsOnlyOneWhereAWordBegins(string text, string? typed) => Assert.Equal(typed, EmojiCodes.TypedAt(text, text.Length)?.Typed);

    [Fact]
    public void EmojisAreFoundWholeInAText()
    {
        const string text = "a 🎉 b 👍🏽 1 ✅";
        Assert.Equal(["🎉", "👍🏽", "✅"], EmojiCodes.In(text).Select(e => text.Substring(e.Start, e.Length)));
        Assert.Empty(EmojiCodes.In("nothing, 1 2 3 #"));
    }

    private static ChatAttachment File(string name) => new(name, 1, () => Task.FromResult<Stream>(new MemoryStream([1])));

    [Fact]
    public async Task WhatDidNotGoIsLeft()
    {
        var going = new ChatOutgoing("words", [File("a"), File("b"), File("c")]);
        var said  = new List<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => going.ApartAsync(
            text => { said.Add(text); return Task.CompletedTask; },
            (file, _) => file.Name == "b" ? throw new InvalidOperationException("no") : Task.Run(() => said.Add(file.Name)), _ => { }));
        Assert.Equal(["words", "a"], said);
        Assert.Equal("", going.Text);
        Assert.Equal(["b", "c"], going.Files.Select(f => f.Name));

        var here = new ChatAttachments();
        here.Add(File("later"));
        here.PutBack(going.Files);
        Assert.Equal(["b", "c", "later"], here.Files.Select(f => f.Name));
        Assert.Equal(3, here.Take().Count);
        Assert.False(here.Any);
    }

    [Fact]
    public async Task AMessageIsChangedOnceSavedAndOnlyWhenItIsAnother()
    {
        var saved = new List<string>();
        var closed = 0;
        ChatLineEdit Of(string text, string? problem = null)
        {
            var edit = new ChatLineEdit(text, true, EveConsole.Services.Jabber.EmoteSet.None, t => { saved.Add(t); return Task.FromResult(problem); });
            edit.Closed += () => closed++;
            return edit;
        }

        await Of("same").SaveAsync();
        Assert.Equal((0, 1), (saved.Count, closed));

        var other = Of("was");
        other.Text = "is";
        await other.SaveAsync();
        Assert.Equal(2, closed);
        Assert.Equal(["is"], saved);

        var refused = Of("was", "Not yours.");
        refused.Text = "is";
        await refused.SaveAsync();
        Assert.Equal(("Not yours.", 2), (refused.Problem, closed));
        refused.Text = " ";
        await refused.SaveAsync();
        Assert.Equal(2, saved.Count);
    }

    [Theory]
    [InlineData("**Tonight** at \\*19\\*", "Tonight at *19*")]
    [InlineData("- one\n- two", "one two")]
    public void AListShowsAMessageInPlainWords(string body, string plain) =>
        Assert.Equal(plain, string.Join(' ', ChatWords.Plain(body).Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries)));
}
