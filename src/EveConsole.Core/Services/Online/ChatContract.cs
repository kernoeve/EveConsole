namespace EveConsole.Services.Online;

// What chat on a server is sent and answers, as openapi.yaml describes it. tools/ServicesCheck holds
// each of these to a copy of that file, by its name there.

/// <summary>Everything a client needs to draw its list, and where to go on from.</summary>
/// <param name="Seq">Goes up with every change to any message. What happened since is asked for by it.</param>
/// <param name="Online">Who is connected, or null on a server that does not say.</param>
/// <param name="Threads">How many of the threads the reader is in have something unread.</param>
/// <param name="Reports">How many reported messages wait for a decision, for an admin. None from a server older than the count.</param>
public sealed record ChatState(
    long Seq, ChatSettings Settings, ChatLimits Limits, bool Admin,
    IReadOnlyList<ChatChannel> Channels, IReadOnlyList<ChatDirect> Directs, IReadOnlyList<long>? Online, int Threads, int Reports = 0);

/// <param name="KeepDays">How long messages are kept, or null for ever.</param>
public sealed record ChatSettings(bool Enabled, bool Directs, bool ShowOnline, int? KeepDays);

/// <param name="ShowOnline">Null is as usual: only on a server for members.</param>
public sealed record ChatSettingsEdit(bool Enabled, bool Directs, bool? ShowOnline, int? KeepDays);

public sealed record ChatLimits(int MaxLength, int MaxImages, long MaxImageBytes, int PerMinute, int PerDay, int MaxReactions);

/// <summary>Who may do something in a channel.</summary>
public static class ChatRule
{
    public const string Everyone = "everyone";
    public const string Groups   = "groups";
    public const string Admins   = "admins";
}

public sealed record ChatRules(string Read, IReadOnlyList<string> ReadGroups, string Post, IReadOnlyList<string> PostGroups, IReadOnlyList<string> ModGroups);

/// <param name="OpenThreads">Whoever may read may answer in threads, also where they may not post.</param>
/// <param name="LastId">The newest message, 0 for none.</param>
/// <param name="Unread">Counted to a hundred.</param>
/// <param name="Rules">Only for an admin.</param>
public sealed record ChatChannel(
    string Id, string Name, string Topic, int Position, bool OpenThreads, int SlowSeconds, bool MayPost, bool MayModerate,
    long ReadId, long LastId, DateTimeOffset? LastAt, int Unread, int Mentions, ChatRules? Rules);

public sealed record ChatChannelEdit(
    string Name, string Topic, int Position, string Read, IReadOnlyList<string> ReadGroups, string Post, IReadOnlyList<string> PostGroups,
    IReadOnlyList<string> ModGroups, bool OpenThreads, int SlowSeconds);

/// <summary>A conversation between two characters.</summary>
/// <param name="Blocked">The reader takes nothing from them.</param>
/// <param name="LastBody">The start of the last message, empty when it was only a picture.</param>
public sealed record ChatDirect(
    string Id, OnlineCharacter With, bool Blocked, string LastBody, long ReadId, long LastId, DateTimeOffset? LastAt, int Unread, int Mentions);

public sealed record ChatWith(long CharacterId);

/// <summary>A picture in a message. ⚠️ It has no address of its own: only a signed-in reader of the channel is given it.</summary>
public sealed record ChatImage(string Id, string Type, long Size, int Width, int Height);

/// <param name="By">Everybody who chose it. It is the same for every reader, so whether it is one's own is looked up here.</param>
public sealed record ChatReaction(string Emoji, IReadOnlyList<OnlineCharacter> By);

/// <param name="ThreadId">The message it answers, or null.</param>
/// <param name="Shown">In the channel itself: every message that is no answer, and an answer that was put there too.</param>
/// <param name="Mentions">Everybody its text names, for showing their names.</param>
/// <param name="RemovedBy">See <see cref="ChatRemoved"/>; null while it is there. A removed one says nothing any more.</param>
/// <param name="Changed">The number of its last change: of two copies, the higher is the newer.</param>
public sealed record ChatMessage(
    long Id, string ChannelId, long? ThreadId, bool Shown, string ClientId, OnlineCharacter Author, string Body, IReadOnlyList<ChatImage> Images,
    IReadOnlyList<OnlineCharacter> Mentions, bool Everyone, IReadOnlyList<ChatReaction> Reactions, int Replies, long? LastReplyId, DateTimeOffset? LastReplyAt,
    DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, string? RemovedBy, long Changed);

/// <summary>Who took a message down.</summary>
public static class ChatRemoved
{
    public const string Author    = "author";
    public const string Moderator = "moderator";
    public const string Admin     = "admin";
    public const string Ban       = "ban";
}

/// <param name="ClientId">Its own, made up here: the same one sent again is kept once.</param>
public sealed record NewChatMessage(string ClientId, string Body, IReadOnlyList<string> Images, long? ThreadId, bool AlsoInChannel);
public sealed record ChatEdit(string Body);

/// <param name="Root">The message a thread is under, or null for a channel.</param>
/// <param name="Messages">The oldest first.</param>
public sealed record ChatPage(ChatMessage? Root, IReadOnlyList<ChatMessage> Messages, bool More);

/// <param name="TooMany">More happened than is worth sending: read what is on screen again.</param>
public sealed record ChatChanges(long Seq, bool TooMany, IReadOnlyList<ChatMessage> Messages);

public sealed record ChatReadSet(long MessageId);
public sealed record ChatRead(long ReadId);
public sealed record ChatTyping(long? ThreadId);
public sealed record ChatTold(bool Told);

public sealed record ChatThread(ChatMessage Root, long ReadId, int Unread);
public sealed record ChatThreads(IReadOnlyList<ChatThread> Threads);
public sealed record ChatPeople(IReadOnlyList<OnlineCharacter> People);

public sealed record ChatBlocks(IReadOnlyList<OnlineCharacter> Blocked);
public sealed record ChatBlock(bool On);
public sealed record ChatBlocked(bool Blocked);

/// <param name="ChannelId">Null is the whole server, which is for admins.</param>
/// <param name="Minutes">Null is for good, and 0 lets them post again.</param>
public sealed record ChatMute(long CharacterId, string? ChannelId, int? Minutes, string Reason);
public sealed record ChatMuted(OnlineCharacter Character, string? ChannelId, DateTimeOffset? Until, string Reason);
public sealed record ChatMutes(IReadOnlyList<ChatMuted> Mutes);

public sealed record ChatSeenMessage(long Id, OnlineCharacter Author, string Body, IReadOnlyList<ChatImage> Images, DateTimeOffset CreatedAt);
public sealed record ChatVersion(string Body, DateTimeOffset ReplacedAt);

/// <summary>What somebody reported, as it was when they did.</summary>
/// <param name="Direct">It was between two people, and the admin is shown no more of it than this.</param>
/// <param name="Earlier">What it said before it was edited.</param>
/// <param name="Before">The five messages before it.</param>
public sealed record ChatSeen(bool Direct, string Channel, ChatSeenMessage Message, IReadOnlyList<ChatVersion> Earlier, IReadOnlyList<ChatSeenMessage> Before);
public sealed record ChatReport(OnlineCharacter Reporter, string Reason, string Note, DateTimeOffset CreatedAt);
public sealed record ChatReported(long MessageId, ChatSeen Seen, bool Removed, IReadOnlyList<ChatReport> Reports);
public sealed record ChatReports(IReadOnlyList<ChatReported> Reports);
public sealed record ChatDecision(bool TakeDown);
public sealed record ChatDecided(int Decided);

/// <summary>What the live connection says: one of these at a time, by its <see cref="Type"/>.</summary>
public sealed record ChatEvent(
    string Type, IReadOnlyList<ChatMessage>? Messages = null, string? ChannelId = null, long? ThreadId = null, long ReadId = 0,
    OnlineCharacter? Character = null, long CharacterId = 0, bool Online = false, int Reports = 0)
{
    public const string Said     = "messages";
    public const string Read     = "read";
    public const string Typing   = "typing";
    public const string Presence = "presence";

    /// <summary>Many messages have changed at once: ask which.</summary>
    public const string Changed  = "changed";

    /// <summary>How many reported messages wait for a decision. Said to admins.</summary>
    public const string Waiting  = "reports";
}
