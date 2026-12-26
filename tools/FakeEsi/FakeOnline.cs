using System.Text.Json;
using EveConsole.Services;
using EveConsole.Services.Online;

namespace EveConsole.Tools.FakeEsi;

/// <summary>
/// The online services of eveconsole.com, made up: comments, shared documents, folders and groups,
/// reports and presence, kept in memory and answered in the shapes of the real ones (tools/ServicesCheck
/// holds those shapes to a copy of the services' own description). With another host it is a server
/// somebody runs for themself.
/// </summary>
public sealed partial class FakeOnline(string host = FakeOnline.Host, string key = FakeOnline.Key)
{
    public const string Host = "api.eveconsole.com";
    public const string Key  = "harness-online-key";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock _lock = new();
    private readonly List<OnlineComment>  _comments  = [];
    private readonly List<OnlineDocument> _documents = [];
    private readonly List<OnlineFolder>   _folders   = [];
    private readonly List<OnlineGroup>    _groups    =
        [new(OnlineGroup.MembersId, "Members", true, []), new(OnlineGroup.AdminsId, "Admins", true, [])];
    private int _made;

    /// <summary>The character the key is for.</summary>
    public OnlineCharacter Me { get; } = new(95_000_001, "Harness Writer");

    /// <summary>How many a page of comments or documents holds.</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>What a call is refused with, until set back to null: a status and one of the services' codes.</summary>
    public (int Status, string Code)? Refuse { get; set; }

    /// <summary>Whether the counts name each subject twice, as they should never do.</summary>
    public bool RepeatCounts { get; set; }

    /// <summary>What it says of itself. eveconsole.com is never asked.</summary>
    public ServerAnswer Server { get; set; } = new("Harness Corporation", "0.3.0", 1, "harness-client", false);

    /// <summary>Whether <see cref="Me"/> runs it.</summary>
    public bool IAmAdmin { get; set; }

    public int NextInSeconds { get; set; } = 600;
    public List<string> Versions { get; } = [];
    public List<(string Id, ReportRequest Report)> Reports { get; } = [];

    public IReadOnlyList<OnlineComment>  Comments  { get { lock (_lock) return [.. _comments]; } }
    public IReadOnlyList<OnlineDocument> Documents { get { lock (_lock) return [.. _documents]; } }
    public IReadOnlyList<OnlineFolder>   Folders   { get { lock (_lock) return [.. _folders.Select(Seen)]; } }
    public IReadOnlyList<OnlineGroup>    Groups    { get { lock (_lock) return [.. _groups]; } }

    /// <summary>Signs the app's database in as <see cref="Me"/>, as a finished browser sign-in leaves it.</summary>
    public async Task SignInAsync(AppPreferencesService prefs)
    {
        var of = host == Host ? "" : $"@https://{host}/";
        await prefs.SetAsync("online.key" + of, key);
        await prefs.SetAsync("online.character_id" + of, Me.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await prefs.SetAsync("online.character_name" + of, Me.Name);
    }

    public OnlineComment AddComment(OnlineSubject subject, OnlineCharacter author, string body, DateTimeOffset at)
    {
        var comment = new OnlineComment(NextId(), subject, author, body, at, null, 1, author == Me, []);
        lock (_lock) _comments.Add(comment);
        return comment;
    }

    public OnlineDocument AddDocument(NewDocument d, OnlineCharacter author, DateTimeOffset at)
    {
        var document = Made(d, author, at);
        lock (_lock) _documents.Add(document);
        return document;
    }

    /// <summary>Answers comments as a server from before reactions does.</summary>
    public bool WithoutReactions { get; set; }

    /// <summary>Somebody else's reaction to a comment.</summary>
    public void AddReaction(OnlineComment to, string emoji, OnlineCharacter who)
    {
        lock (_lock)
        {
            var at = _comments.FindIndex(c => c.Id == to.Id);
            _comments[at] = _comments[at] with { Reactions = React(_comments[at].Reactions ?? [], emoji, true, who) };
        }
    }

    private List<OnlineReaction> React(IReadOnlyList<OnlineReaction> had, string emoji, bool on, OnlineCharacter who)
    {
        var was = had.FirstOrDefault(r => r.Emoji == emoji) ?? new OnlineReaction(emoji, 0, [], false);
        var names = was.Who.Where(n => n != who.Name).ToList();
        if (on) names.Add(who.Name);
        var now = had.Where(r => r.Emoji != emoji).ToList();
        if (names.Count > 0) now.Add(new OnlineReaction(emoji, names.Count, names, who == Me ? on : was.Mine));
        return [.. now.OrderByDescending(r => r.Count)];
    }

    private static string NameOf(string icon) => $"icon-{icon.Length}-{icon[^12..]}";

    private OnlineDocument Made(NewDocument d, OnlineCharacter author, DateTimeOffset at) =>
        new(NextId(), d.Type, d.Title, Excerpt(d.Type, d.Body), d.Tags, d.Subjects, author, at, at, 1, author == Me, d.Body, d.Url, d.FolderId, null, author == Me, Reactions: []);

    /// <summary>Makes a folder, as an admin would.</summary>
    /// <param name="add">Who may add to it, or null to go by the folder above.</param>
    public OnlineFolder AddFolder(string name, string? add, string? parentId = null, IReadOnlyList<string>? groups = null, bool? sharedEdit = null)
    {
        lock (_lock) return Keep(NextId(), new FolderSet(name, parentId, 0, add, groups ?? [], sharedEdit));
    }

    private OnlineFolder Keep(string id, FolderSet set)
    {
        var folder = new OnlineFolder(id, set.ParentId, set.Name, set.Position, 0, new FolderRules(set.Add, set.Groups, set.SharedEdit), "", [], false, false);
        var at = _folders.FindIndex(f => f.Id == id);
        if (at < 0) _folders.Add(folder); else _folders[at] = folder;
        return Seen(folder);
    }

    /// <summary>A folder with what its rules come to: its own, or those of the first above that has any.</summary>
    private OnlineFolder Seen(OnlineFolder folder)
    {
        List<OnlineFolder> up = [folder];
        while (up[^1].ParentId is { } above) up.Add(_folders.Single(f => f.Id == above));
        var rules = up.Find(f => f.Own.Add is not null)?.Own;
        var add   = rules?.Add ?? FolderAdd.Admins;
        var let   = _groups.Where(g => rules?.Groups.Contains(g.Id) == true).ToList();
        return folder with
        {
            Documents = _documents.Count(d => d.FolderId == folder.Id), Add = add, Groups = [.. let.Select(g => new GroupName(g.Id, g.Name))],
            SharedEdit = up.Find(f => f.Own.SharedEdit is not null)?.Own.SharedEdit == true,
            MayAdd = IAmAdmin || add == FolderAdd.Everyone || (add == FolderAdd.Groups && let.Exists(g => g.Members.Contains(new(GroupMemberKind.Character, Me.Id)))),
        };
    }

    /// <summary>What keeps something out of a folder, or null when nothing does.</summary>
    private FakeResponse? Barred(string? folderId) =>
        folderId is null ? null
        : _folders.Find(f => f.Id == folderId) is not { } folder ? Refused(400, "bad_folder")
        : Seen(folder).MayAdd ? null : Refused(403, "folder_closed");

    public void RemoveDocuments(Predicate<OnlineDocument> which) { lock (_lock) _documents.RemoveAll(which); }

    private string NextId() => Interlocked.Increment(ref _made).ToString("x32", System.Globalization.CultureInfo.InvariantCulture);

    private static string Excerpt(string type, string body) =>
        type is OnlineDocumentType.Article or OnlineDocumentType.Link ? body.Length > 200 ? body[..200] : body : "";

    // ── Answering ────────────────────────────────────────────────────────────

    public void Install(FakeWeb web)
    {
        void On(HttpMethod method, string template, Func<FakeCall, FakeResponse> answer) => web.Map(host, method, template, call =>
        {
            if (Refuse is { } no) return Refused(no.Status, no.Code);
            if (call.Headers.GetValueOrDefault("Authorization") != $"Bearer {key}") return Refused(401, "not_signed_in");
            lock (_lock) return answer(call);
        });

        void Admin(HttpMethod method, string template, Func<FakeCall, FakeResponse> answer) =>
            On(method, template, call => IAmAdmin ? answer(call) : Refused(403, "not_admin"));

        web.Unmap(host);   // One made by an earlier scenario would go on answering.
        web.Map(host, HttpMethod.Get, "v1/server", _ => Ok(Server));
        InstallChat(On);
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
            return Ok(new CommentPage(about, Count(about), WithoutReactions ? [.. page.Select(c => c with { Reactions = null })] : page, next));
        });
        On(HttpMethod.Post, "v1/comments", call =>
        {
            var sent = Read<NewComment>(call);
            var made = new OnlineComment(NextId(), sent.Subject, Me, sent.Body, call.At, null, 1, true, []);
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
                .Where(d => !q.ContainsKey("browsable") || d.FolderId is not null)
                .Where(d => !q.TryGetValue("folder", out var folder) || d.FolderId == folder)
                .Where(d => !q.TryGetValue("q", out var words) || d.Title.Contains(words, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.UpdatedAt)
                .Select(d => new ListedDocument(d.Id, d.Type, d.Title, d.Excerpt, d.Tags, d.Subjects, d.Author, d.CreatedAt, d.UpdatedAt, d.Version, d.Mine, d.Url, d.FolderId, d.EditedBy, d.MayEdit, d.Icon is null ? null : NameOf(d.Icon)))], call);
            return Ok(new DocumentPage(page, next, _documents.Where(d => d.Icon is not null).Select(d => d.Icon!).Distinct().ToDictionary(NameOf)));
        });
        On(HttpMethod.Post, "v1/documents", call =>
        {
            var d = Read<NewDocument>(call);
            if (Barred(d.FolderId) is { } no) return no;
            if (d.Type == OnlineDocumentType.Link && !Uri.TryCreate(d.Url, UriKind.Absolute, out _)) return Refused(400, "bad_address");
            var made = Made(d, Me, call.At);
            _documents.Add(made);
            return Ok(made, 201);
        });
        On(HttpMethod.Get, "v1/documents/{}", call => _documents.Find(d => d.Id == call.Args[0]) is { } d ? Ok(d) : Refused(404, "not_found"));
        On(HttpMethod.Put, "v1/documents/{}", call =>
        {
            var at = _documents.FindIndex(d => d.Id == call.Args[0] && (d.Mine || d.MayEdit));
            if (at < 0) return Refused(404, "not_found");
            var (was, edit) = (_documents[at], Read<DocumentEdit>(call));
            if (edit.Version != was.Version) return Refused(409, "changed");
            return Ok(_documents[at] = was with
            {
                Title = edit.Title, Body = edit.Body, Excerpt = Excerpt(was.Type, edit.Body), Tags = edit.Tags, Subjects = edit.Subjects,
                UpdatedAt = call.At, Version = was.Version + 1, Url = edit.Url, Icon = edit.Url == was.Url ? was.Icon : null, EditedBy = was.Mine ? null : Me,
            });
        });
        On(HttpMethod.Put, "v1/documents/{}/folder", call =>
        {
            var to = Read<DocumentMove>(call).FolderId;
            var at = _documents.FindIndex(d => d.Id == call.Args[0] && (d.Mine || IAmAdmin));
            if (at < 0) return Refused(404, "not_found");
            return Barred(to) ?? Ok(_documents[at] = _documents[at] with { FolderId = to });
        });
        On(HttpMethod.Put, "v1/documents/{}/icon", call =>
        {
            var at = _documents.FindIndex(d => d.Id == call.Args[0] && d.Type == OnlineDocumentType.Link && (d.Mine || d.MayEdit));
            return at < 0 ? Refused(404, "not_found") : Ok(_documents[at] = _documents[at] with { Icon = Read<LinkIcon>(call).Icon });
        });
        On(HttpMethod.Delete, "v1/documents/{}", call => Removed(_documents.RemoveAll(d => d.Id == call.Args[0] && d.Mine)));

        On(HttpMethod.Get, "v1/folders", _ => Ok(new FolderList([.. _folders.Select(Seen)], IAmAdmin)));
        Admin(HttpMethod.Post, "v1/folders", call => Ok(Keep(NextId(), Read<FolderSet>(call)), 201));
        Admin(HttpMethod.Put, "v1/folders/{}", call => Ok(Keep(call.Args[0], Read<FolderSet>(call))));
        Admin(HttpMethod.Delete, "v1/folders/{}", call =>
            _folders.Exists(f => f.ParentId == call.Args[0]) || _documents.Exists(d => d.FolderId == call.Args[0]) ? Refused(409, "not_empty") : Removed(_folders.RemoveAll(f => f.Id == call.Args[0])));

        Admin(HttpMethod.Get, "v1/groups", _ => Ok(new GroupList([.. _groups])));
        Admin(HttpMethod.Post, "v1/groups", call =>
        {
            var sent = Read<GroupSet>(call);
            _groups.Add(new OnlineGroup(NextId(), sent.Name, false, sent.Members));
            return Ok(_groups[^1], 201);
        });
        Admin(HttpMethod.Put, "v1/groups/{}", call =>
        {
            var at = _groups.FindIndex(g => g.Id == call.Args[0]);
            if (at < 0) return Refused(404, "not_found");
            var sent = Read<GroupSet>(call);
            return Ok(_groups[at] = _groups[at] with { Name = _groups[at].BuiltIn ? _groups[at].Name : sent.Name, Members = sent.Members });
        });
        Admin(HttpMethod.Delete, "v1/groups/{}", call =>
            _folders.Exists(f => f.Own.Groups.Contains(call.Args[0])) ? Refused(409, "in_use") : Removed(_groups.RemoveAll(g => g.Id == call.Args[0] && !g.BuiltIn)));

        On(HttpMethod.Put, "v1/content/{}/reactions", call =>
        {
            var (set, id) = (Read<ReactionSet>(call), call.Args[0]);
            var (comment, document) = (_comments.FindIndex(c => c.Id == id), _documents.FindIndex(d => d.Id == id));
            if (comment < 0 && document < 0) return Refused(404, "not_found");
            var now = React((comment >= 0 ? _comments[comment].Reactions : _documents[document].Reactions) ?? [], set.Emoji, set.On, Me);
            if (comment >= 0) _comments[comment] = _comments[comment] with { Reactions = now };
            else _documents[document] = _documents[document] with { Reactions = now };
            return Ok(new ReactionsAnswer(now));
        });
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
