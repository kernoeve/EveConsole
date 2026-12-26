using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.Jabber;

namespace EveConsole.Services.Online;

/// <summary>A message with the server it is on, which its pictures and everything done to it need.</summary>
public sealed record EveChatSaid(EveChatSession Session, ChatMessage Message)
{
    public bool IsOwn => Message.Author.Id == Session.Me.CharacterId;

    /// <summary>Whether a message is gone, as <see cref="JabberDeleted"/> has it.</summary>
    public static int DeletedAs(ChatMessage m) => m.RemovedBy switch
    {
        null               => JabberDeleted.No,
        ChatRemoved.Author => JabberDeleted.BySender,
        _                  => JabberDeleted.ByModerator,
    };

    /// <summary>The reactions to a message, as this character sees them.</summary>
    public static List<JabberReactionCount> ReactionsOf(EveChatSession s, ChatMessage m) =>
        [.. m.Reactions.Select(r => new JabberReactionCount(r.Emoji, r.By.Count, [.. r.By.Select(b => b.Name)], r.By.Any(b => b.Id == s.Me.CharacterId)))];

    /// <summary>Makes this character's reactions to a message the ones given: each emoji added or taken off since.</summary>
    public static async Task ReactAsync(EveChatSession s, ChatMessage m, IReadOnlyCollection<string> emojis, CancellationToken ct = default)
    {
        var mine = ReactionsOf(s, m).Where(r => r.Mine).Select(r => r.Emoji).ToHashSet();
        foreach (var emoji in mine.Except(emojis).Concat(emojis.Except(mine)).ToList())
            if ((await s.ReactAsync(m.Id, emoji, !mine.Contains(emoji), ct)) is { Ok: false } refused) throw new InvalidOperationException(refused.Error);
    }

    /// <summary>Puts a picture on the server, for a message still to be sent. Throws with why not.</summary>
    public static async Task<ChatImage> UploadAsync(EveChatSession s, Stream content, CancellationToken ct = default)
    {
        var most = s.State?.Limits.MaxImageBytes ?? 0;
        using var whole = new MemoryStream();
        var part = new byte[64 * 1024];
        for (int got; (got = await content.ReadAsync(part, ct)) > 0;)
        {
            if (whole.Length + got > most) throw new InvalidOperationException(SettingsText.OnlineErrTooLarge);
            whole.Write(part, 0, got);
        }
        var bytes = whole.ToArray();
        // ⚠️ By what is in it, never by its name: the server goes by that too.
        var type = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png"
                 : bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
                 : throw new InvalidOperationException(EveChatText.ErrNotAnImage);
        var answer = await s.UploadAsync(bytes, type, ct);
        return answer.Value ?? throw new InvalidOperationException(answer.Error);
    }
}
