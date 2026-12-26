using System.Text.Json;
using EveConsole.Services;
using EveConsole.Services.Online;

namespace EveConsole.Tools.FakeEsi;

/// <summary>
/// The online services of eveconsole.com, made up: comments, shared documents, reports and presence,
/// kept in memory and answered in the shapes of the real ones (tools/ServicesCheck holds those shapes
/// to a copy of the services' own description).
/// </summary>
public sealed class FakeOnline
{
    public const string Host = "api.eveconsole.com";
    public const string Key  = "harness-online-key";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock _lock = new();
    private readonly List<OnlineComment>  _comments  = [];
    private readonly List<OnlineDocument> _documents = [];
    private int _made;

    /// <summary>The character the key is for.</summary>
    public OnlineCharacter Me { get; } = new(95_000_001, "Harness Writer");

    /// <summary>How many a page of comments or documents holds.</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>What a call is refused with, until set back to null: a status and one of the services' codes.</summary>
    public (int Status, string Code)? Refuse { get; set; }

    /// <summary>Whether the counts name each subject twice, as they should never do.</summary>
    public bool RepeatCounts { get; set; }

    public int NextInSeconds { get; set; } = 600;
    public List<string> Versions { get; } = [];
    public List<(string Id, ReportRequest Report)> Reports { get; } = [];

    public IReadOnlyList<OnlineComment>  Comments  { get { lock (_lock) return [.. _comments]; } }
    public IReadOnlyList<OnlineDocument> Documents { get { lock (_lock) return [.. _documents]; } }

    /// <summary>Signs the app's database in as <see cref="Me"/>, as a finished browser sign-in leaves it.</summary>
    public async Task SignInAsync(AppPreferencesService prefs)
    {
        await prefs.SetAsync("online.key", Key);
        await prefs.SetAsync("online.character_id", Me.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await prefs.SetAsync("online.character_name", Me.Name);
    }

    public OnlineComment AddComment(OnlineSubject subject, OnlineCharacter author, string body, DateTimeOffset at)
    {
        var comment = new OnlineComment(NextId(), subject, author, body, at, null, 1, author == Me);
        lock (_lock) _comments.Add(comment);
        return comment;
    }

    public OnlineDocument AddDocument(NewDocument d, OnlineCharacter author, DateTimeOffset at)
    {
        var document = new OnlineDocument(NextId(), d.Type, d.Title, Excerpt(d.Type, d.Body), d.Tags, d.Subjects, author, at, at, 1, author == Me, d.Body);
        lock (_lock) _documents.Add(document);
        return document;
    }

    public void RemoveDocuments(Predicate<OnlineDocument> which) { lock (_lock) _documents.RemoveAll(which); }

    private string NextId() => Interlocked.Increment(ref _made).ToString("x32", System.Globalization.CultureInfo.InvariantCulture);

    private static string Excerpt(string type, string body) =>
        type == OnlineDocumentType.Article ? body.Length > 200 ? body[..200] : body : "";

    // ── Answering ────────────────────────────────────────────────────────────

    public void Install(FakeWeb web)
    {
        void On(HttpMethod method, string template, Func<FakeCall, FakeResponse> answer) => web.Map(Host, method, template, call =>
        {
            if (Refuse is { } no) return Refused(no.Status, no.Code);
            if (call.Headers.GetValueOrDefault("Authorization") != $"Bearer {Key}") return Refused(401, "not_signed_in");
            lock (_lock) return answer(call);
        });

        On(HttpMethod.Post, "v1/auth/sign-out", _ => Ok(new { signedOut = true }));
        On(HttpMethod.Get, "v1/me", _ => Ok(new
        {
            character = Me,
            limits = new { maxStoredBytes = 100_000_000, maxUploadsPerDay = 100 },
            usage  = new { storedBytes = 0, uploadsToday = 0 },
        }));
        On(HttpMethod.Post, "v1/presence", call =>
        {
            Versions.Add(Read<PresenceRequest>(call).Version);
            return Ok(new PresenceAnswer(NextInSeconds));
        });

        On(HttpMethod.Get, "v1/subjects/{}", call => Ok(new SubjectCounts(call.Args[0],
            [.. _comments.Select(c => c.Subject).Concat(_documents.SelectMany(d => d.Subjects)).Where(s => s.Kind == call.Args[0]).Distinct()
                .SelectMany(s => Enumerable.Repeat(Count(s), RepeatCounts ? 2 : 1))])));

        On(HttpMethod.Get, "v1/comments", call =>
        {
            var about = Subject(call.Query["subject"]);
            var (page, next) = Page([.. _comments.Where(c => c.Subject == about).OrderByDescending(c => c.CreatedAt)], call);
            return Ok(new CommentPage(about, Count(about), page, next));
        });
        On(HttpMethod.Post, "v1/comments", call =>
        {
            var sent = Read<NewComment>(call);
            var made = new OnlineComment(NextId(), sent.Subject, Me, sent.Body, call.At, null, 1, true);
            _comments.Add(made);
            return Ok(made, 201);
        });
        On(HttpMethod.Put, "v1/comments/{}", call =>
        {
            var at = _comments.FindIndex(c => c.Id == call.Args[0] && c.Mine);
            if (at < 0) return Refused(404, "not_found");
            return Ok(_comments[at] = _comments[at] with { Body = Read<CommentEdit>(call).Body, EditedAt = call.At, Version = _comments[at].Version + 1 });
        });
        On(HttpMethod.Delete, "v1/comments/{}", call => Removed(_comments.RemoveAll(c => c.Id == call.Args[0] && c.Mine)));

        On(HttpMethod.Get, "v1/documents", call =>
        {
            var q = call.Query;
            var about = q.TryGetValue("subject", out var s) ? Subject(s) : null;
            var (page, next) = Page([.. _documents
                .Where(d => !q.TryGetValue("type", out var type) || d.Type == type)
                .Where(d => about is null || d.Subjects.Contains(about))
                .Where(d => !q.TryGetValue("author", out var who) || (who == "me" && d.Mine))
                .Where(d => !q.TryGetValue("tag", out var tag) || d.Tags.Contains(tag))
                .Where(d => !q.TryGetValue("q", out var words) || d.Title.Contains(words, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.UpdatedAt)
                .Select(d => new ListedDocument(d.Id, d.Type, d.Title, d.Excerpt, d.Tags, d.Subjects, d.Author, d.CreatedAt, d.UpdatedAt, d.Version, d.Mine))], call);
            return Ok(new DocumentPage(page, next));
        });
        On(HttpMethod.Post, "v1/documents", call =>
        {
            var d = Read<NewDocument>(call);
            var made = new OnlineDocument(NextId(), d.Type, d.Title, Excerpt(d.Type, d.Body), d.Tags, d.Subjects, Me, call.At, call.At, 1, true, d.Body);
            _documents.Add(made);
            return Ok(made, 201);
        });
        On(HttpMethod.Get, "v1/documents/{}", call => _documents.Find(d => d.Id == call.Args[0]) is { } d ? Ok(d) : Refused(404, "not_found"));
        On(HttpMethod.Put, "v1/documents/{}", call =>
        {
            var at = _documents.FindIndex(d => d.Id == call.Args[0] && d.Mine);
            if (at < 0) return Refused(404, "not_found");
            var (was, edit) = (_documents[at], Read<DocumentEdit>(call));
            if (edit.Version != was.Version) return Refused(409, "changed");
            return Ok(_documents[at] = was with
            {
                Title = edit.Title, Body = edit.Body, Excerpt = Excerpt(was.Type, edit.Body), Tags = edit.Tags, Subjects = edit.Subjects,
                UpdatedAt = call.At, Version = was.Version + 1,
            });
        });
        On(HttpMethod.Delete, "v1/documents/{}", call => Removed(_documents.RemoveAll(d => d.Id == call.Args[0] && d.Mine)));

        On(HttpMethod.Delete, "v1/content/mine", _ => Ok(new RemovedAnswer(_comments.RemoveAll(c => c.Mine) + _documents.RemoveAll(d => d.Mine))));
        On(HttpMethod.Post, "v1/content/{}/report", call =>
        {
            Reports.Add((call.Args[0], Read<ReportRequest>(call)));
            return Ok(new ReportedAnswer(true));
        });
    }

    private SubjectCount Count(OnlineSubject about) =>
        new(about.Id, _comments.Count(c => c.Subject == about), _documents.Count(d => d.Subjects.Contains(about)));

    private (IReadOnlyList<T> Page, string? Next) Page<T>(List<T> all, FakeCall call)
    {
        var from = call.Query.TryGetValue("cursor", out var c) ? int.Parse(c, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var next = from + PageSize;
        return ([.. all.Skip(from).Take(PageSize)], next < all.Count ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    private static OnlineSubject Subject(string named)
    {
        var parts = named.Split(':');
        return new OnlineSubject(parts[0], long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static T Read<T>(FakeCall call) => JsonSerializer.Deserialize<T>(call.Body, Json)!;
    private static FakeResponse Ok(object value, int status = 200) => FakeResponse.Text(JsonSerializer.Serialize(value, value.GetType(), Json), "application/json", status);
    private static FakeResponse Removed(int count) => count == 0 ? Refused(404, "not_found") : Ok(new RemovedAnswer(count));
    private static FakeResponse Refused(int status, string code) => Ok(new { error = code, message = "Refused by the made-up service." }, status);
}
