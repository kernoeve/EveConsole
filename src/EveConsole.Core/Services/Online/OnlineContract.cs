using System.Text.Json.Serialization;

namespace EveConsole.Services.Online;

// What the online services are sent and answer, as openapi.yaml describes it. The names here are the
// names there: tools/ServicesCheck holds each of these to a copy of that file.

/// <summary>What a comment or a document is about: an EVE id with its kind.</summary>
public sealed record OnlineSubject(string Kind, long Id)
{
    public const string Type          = "type";
    public const string System        = "system";
    public const string Constellation = "constellation";
    public const string Region        = "region";
    public const string Station       = "station";

    /// <summary>As a query names it: "type:587".</summary>
    public override string ToString() => $"{Kind}:{Id}";
}

public sealed record OnlineCharacter(long Id, string Name);

/// <summary>What a server says of itself, before anybody signs in.</summary>
public sealed record ServerAnswer(string Name, string Version, int Protocol, string EveClientId, bool Open);

public sealed record SubjectCount(long Id, int Comments, int Documents);
public sealed record SubjectCounts(string Kind, IReadOnlyList<SubjectCount> Subjects);

/// <summary>One emoji under a comment or a document.</summary>
/// <param name="Who">The names of the first who chose it; <paramref name="Count"/> is of them all.</param>
public sealed record OnlineReaction(string Emoji, int Count, IReadOnlyList<string> Who, bool Mine);
public sealed record ReactionSet(string Emoji, bool On);
public sealed record ReactionsAnswer(IReadOnlyList<OnlineReaction> Reactions);

/// <param name="Reactions">Null from a server older than they are, where nobody can react.</param>
public sealed record OnlineComment(
    string Id, OnlineSubject Subject, OnlineCharacter Author, string Body,
    DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, int Version, bool Mine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OnlineReaction>? Reactions = null);

public sealed record CommentPage(
    OnlineSubject Subject, SubjectCount Counts, IReadOnlyList<OnlineComment> Comments, string? NextCursor);

public sealed record NewComment(OnlineSubject Subject, string Body);
public sealed record CommentEdit(string Body);

/// <summary>The kinds of shared document.</summary>
public static class OnlineDocumentType
{
    public const string Article = "article";
    public const string Fit     = "fit";
    public const string Layout  = "layout";

    /// <summary>A page on another site: its address and a few words, never the page itself.</summary>
    public const string Link    = "link";
}

/// <summary>A document in a list: everything but its text, of which an article shows its start.</summary>
/// <param name="Url">Where a link goes.</param>
/// <param name="FolderId">The folder it can be browsed in, or null.</param>
/// <param name="EditedBy">Who last changed it, when that was not its author.</param>
/// <param name="Icon">The icon of the site a link goes to: a PNG in base64 once <see cref="CommunityService"/> has read the list.</param>
public sealed record ListedDocument(
    string Id, string Type, string Title, string Excerpt, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects,
    OnlineCharacter Author, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, bool Mine,
    string? Url = null, string? FolderId = null, OnlineCharacter? EditedBy = null, bool MayEdit = false, string? Icon = null);

/// <summary>A document with its text: Markdown for an article, EFT text for a fit, JSON for a layout.</summary>
public sealed record OnlineDocument(
    string Id, string Type, string Title, string Excerpt, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects,
    OnlineCharacter Author, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, bool Mine, string Body,
    string? Url = null, string? FolderId = null, OnlineCharacter? EditedBy = null, bool MayEdit = false, string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OnlineReaction>? Reactions = null);

/// <param name="Icons">The pictures the links are listed with, by the name each document's Icon gives. Left out by a server older than they are.</param>
public sealed record DocumentPage(IReadOnlyList<ListedDocument> Documents, string? NextCursor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Icons = null);

/// <param name="Icon">A small PNG in base64, or null for none.</param>
public sealed record LinkIcon(string? Icon);

public sealed record NewDocument(
    string Type, string Title, string Body, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FolderId = null);

/// <param name="Version">The version the change was made from: one made from an older is refused.</param>
public sealed record DocumentEdit(
    string Title, string Body, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects, int Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url = null);

/// <summary>Where a document can be browsed: a folder, or null for none.</summary>
public sealed record DocumentMove(string? FolderId);

// ── Folders, and who may add to them ─────────────────────────────────────────

/// <summary>Who may add to a folder.</summary>
public static class FolderAdd
{
    public const string Everyone = "everyone";
    public const string Groups   = "groups";
    public const string Admins   = "admins";
}

public sealed record GroupName(string Id, string Name);

/// <summary>What a folder itself says. Null goes by the folder above.</summary>
public sealed record FolderRules(string? Add, IReadOnlyList<string> Groups, bool? SharedEdit);

/// <param name="ParentId">Null for one directly under the root, where only admins may add.</param>
/// <param name="Documents">How many are in it, not counting the folders inside.</param>
/// <param name="Own">What it says itself; the rest is what that comes to, with the folders above.</param>
/// <param name="SharedEdit">Whether whoever may add here may also change what others put here.</param>
/// <param name="MayAdd">Whether the signed-in character may.</param>
public sealed record OnlineFolder(
    string Id, string? ParentId, string Name, int Position, int Documents, FolderRules Own,
    string Add, IReadOnlyList<GroupName> Groups, bool SharedEdit, bool MayAdd);

public sealed record FolderList(IReadOnlyList<OnlineFolder> Folders, bool MayManage);

/// <summary>A folder as an admin makes or changes it.</summary>
public sealed record FolderSet(string Name, string? ParentId, int Position, string? Add, IReadOnlyList<string> Groups, bool? SharedEdit);

/// <summary>The kinds of thing a group can hold. A corporation or an alliance means whoever is in it now.</summary>
public static class GroupMemberKind
{
    public const string Character   = "character";
    public const string Corporation = "corporation";
    public const string Alliance    = "alliance";
}

public sealed record GroupMember(string Kind, long Id);

/// <summary>A list of who. Two are always there: who may use the server, and who runs it.</summary>
public sealed record OnlineGroup(string Id, string Name, bool BuiltIn, IReadOnlyList<GroupMember> Members)
{
    public const string MembersId = "members", AdminsId = "admins";
}

public sealed record GroupList(IReadOnlyList<OnlineGroup> Groups);
public sealed record GroupSet(string Name, IReadOnlyList<GroupMember> Members);

public sealed record RemovedAnswer(int Removed);

/// <summary>Why something is reported, in the service's own words.</summary>
public static class ReportReason
{
    public const string Spam         = "spam";
    public const string Abuse        = "abuse";
    public const string PersonalInfo = "personal_info";
    public const string Scam         = "scam";
    public const string Wrong        = "wrong";
    public const string Other        = "other";
}

public sealed record ReportRequest(string Reason, string Note);
public sealed record ReportedAnswer(bool Reported);

public sealed record PresenceRequest(string Version);
public sealed record PresenceAnswer(int NextInSeconds);
