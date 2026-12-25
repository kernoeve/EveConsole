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

public sealed record SubjectCount(long Id, int Comments, int Documents);
public sealed record SubjectCounts(string Kind, IReadOnlyList<SubjectCount> Subjects);

public sealed record OnlineComment(
    string Id, OnlineSubject Subject, OnlineCharacter Author, string Body,
    DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, int Version, bool Mine);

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
}

/// <summary>A document in a list: everything but its text, of which an article shows its start.</summary>
public sealed record ListedDocument(
    string Id, string Type, string Title, string Excerpt, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects,
    OnlineCharacter Author, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, bool Mine);

/// <summary>A document with its text: Markdown for an article, EFT text for a fit, JSON for a layout.</summary>
public sealed record OnlineDocument(
    string Id, string Type, string Title, string Excerpt, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects,
    OnlineCharacter Author, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, bool Mine, string Body);

public sealed record DocumentPage(IReadOnlyList<ListedDocument> Documents, string? NextCursor);

public sealed record NewDocument(
    string Type, string Title, string Body, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects);

/// <param name="Version">The version the change was made from: one made from an older is refused.</param>
public sealed record DocumentEdit(
    string Title, string Body, IReadOnlyList<string> Tags, IReadOnlyList<OnlineSubject> Subjects, int Version);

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
