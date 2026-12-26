namespace EveConsole.Services.Online;

/// <summary>How many comments and documents a subject has.</summary>
public readonly record struct CommunityCount(int Comments, int Documents)
{
    public int Total => Comments + Documents;
}

/// <summary>What to list of the shared documents.</summary>
public sealed record DocumentQuery(
    string? Type = null, OnlineSubject? Subject = null, bool Mine = false, string? Text = null, string? Tag = null, string? Cursor = null,
    string? Folder = null, bool Browsable = false);

/// <summary>
/// Comments, and shared articles, fits and layouts, on one server. What is posted is there for
/// everybody signed in to that server to read.
///
/// <para>⚠️ Everything read here was written by strangers. It is shown as text and goes nowhere
/// else: it is not kept in the database, where the AI agent's queries would find it and could take
/// it for the user's own words.</para>
/// </summary>
public class CommunityService(OnlineServices online)
{
    /// <summary>How many subjects a document can be linked to. The service refuses more.</summary>
    public const int MostSubjects = 20;

    /// <summary>Raised after something is posted, changed or removed here, with what it was about.</summary>
    public event Action<IReadOnlyList<OnlineSubject>>? Changed;

    /// <summary>Raised when who is signed in changes.</summary>
    public event Action? AccountChanged
    {
        add    => online.AccountChanged += value;
        remove => online.AccountChanged -= value;
    }

    public Task<OnlineAccount?> AccountAsync(CancellationToken ct = default) => online.AccountAsync(ct);

    // ── What has anything ────────────────────────────────────────────────────

    // One call covers every subject of a kind, so moving from item to item asks for nothing.
    private static readonly TimeSpan CountsKept = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, KeptCounts> _counts = [];
    private readonly Lock _countsLock = new();
    private static readonly TimeSpan FailureKept = TimeSpan.FromMinutes(1);
    private sealed record KeptCounts(DateTimeOffset At, Task<Dictionary<long, CommunityCount>?> Read)
    {
        /// <summary>A read that failed is tried again sooner, though not for each item looked at meanwhile.</summary>
        public bool IsFresh(DateTimeOffset now) =>
            now - At < (Read.IsFaulted || Read is { IsCompletedSuccessfully: true, Result: null } ? FailureKept : CountsKept);
    }

    /// <summary>How much a subject has, or null when that is not known: signed out, or no answer.</summary>
    public async Task<CommunityCount?> CountAsync(OnlineSubject subject, CancellationToken ct = default)
    {
        if (await online.AccountAsync(ct) is null) return null;

        // Several panels ask at once, and one call answers them all.
        KeptCounts? kept;
        lock (_countsLock)
        {
            var now = AppClock.UtcNow;
            if (!_counts.TryGetValue(subject.Kind, out kept) || !kept.IsFresh(now))
                _counts[subject.Kind] = kept = new KeptCounts(now, Task.Run(() => ReadCountsAsync(subject.Kind)));
        }

        return await kept.Read.WaitAsync(ct) is { } counts ? counts.GetValueOrDefault(subject.Id) : null;
    }

    private async Task<Dictionary<long, CommunityCount>?> ReadCountsAsync(string kind)
    {
        var answer = await online.CallAsync<SubjectCounts>(HttpMethod.Get, $"v1/subjects/{kind}");
        if (answer.Value is not { } read) return null;

        // Not ToDictionary: an id sent twice is no reason to have no counts at all.
        var counts = new Dictionary<long, CommunityCount>();
        foreach (var s in read.Subjects) counts[s.Id] = new CommunityCount(s.Comments, s.Documents);
        return counts;
    }

    private void RaiseChanged(params IReadOnlyList<OnlineSubject> subjects)
    {
        lock (_countsLock)
        {
            foreach (var subject in subjects) _counts.Remove(subject.Kind);
        }
        Changed?.Invoke(subjects);
    }

    // ── Comments ─────────────────────────────────────────────────────────────

    public Task<OnlineAnswer<CommentPage>> CommentsAsync(OnlineSubject subject, string? cursor = null, CancellationToken ct = default) =>
        online.CallAsync<CommentPage>(HttpMethod.Get, "v1/comments" + Query(("subject", subject.ToString()), ("cursor", cursor)), ct: ct);

    public async Task<OnlineAnswer<OnlineComment>> PostCommentAsync(OnlineSubject subject, string body, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<OnlineComment>(HttpMethod.Post, "v1/comments", new NewComment(subject, body), ct: ct);
        if (answer.Ok) RaiseChanged(subject);
        return answer;
    }

    public Task<OnlineAnswer<OnlineComment>> EditCommentAsync(string id, string body, CancellationToken ct = default) =>
        online.CallAsync<OnlineComment>(HttpMethod.Put, $"v1/comments/{id}", new CommentEdit(body), ct: ct);

    public async Task<OnlineAnswer<RemovedAnswer>> RemoveCommentAsync(OnlineComment comment, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<RemovedAnswer>(HttpMethod.Delete, $"v1/comments/{comment.Id}", ct: ct);
        if (answer.Ok) RaiseChanged(comment.Subject);
        return answer;
    }

    /// <summary>
    /// Puts an emoji to a comment or a document, or takes this character's own back; answers with all of them
    /// as they are now. ⚠️ Not told as a change: every list on screen would be read again for it.
    /// </summary>
    public Task<OnlineAnswer<ReactionsAnswer>> ReactAsync(string id, string emoji, bool on, CancellationToken ct = default) =>
        online.CallAsync<ReactionsAnswer>(HttpMethod.Put, $"v1/content/{id}/reactions", new ReactionSet(emoji, on), ct: ct);

    // ── Documents ────────────────────────────────────────────────────────────

    public async Task<OnlineAnswer<DocumentPage>> DocumentsAsync(DocumentQuery query, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<DocumentPage>(HttpMethod.Get, "v1/documents" + Query(
            ("type", query.Type), ("subject", query.Subject?.ToString()), ("author", query.Mine ? "me" : null),
            ("q", query.Text), ("tag", query.Tag), ("folder", query.Folder), ("browsable", query.Browsable ? "true" : null), ("cursor", query.Cursor)), ct: ct);
        // A page names its pictures, each sent once: from here on a link has its own.
        return answer.Value is { } page
            ? answer with { Value = page with { Documents = [.. page.Documents.Select(d => d.Icon is null ? d : d with { Icon = page.Icons?.GetValueOrDefault(d.Icon) })] } }
            : answer;
    }

    public Task<OnlineAnswer<OnlineDocument>> DocumentAsync(string id, CancellationToken ct = default) =>
        online.CallAsync<OnlineDocument>(HttpMethod.Get, $"v1/documents/{Uri.EscapeDataString(id)}", ct: ct);

    public async Task<OnlineAnswer<OnlineDocument>> ShareAsync(NewDocument document, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<OnlineDocument>(HttpMethod.Post, "v1/documents", document, ct: ct);
        if (answer.Ok) RaiseChanged(document.Subjects);
        return answer;
    }

    public async Task<OnlineAnswer<OnlineDocument>> EditDocumentAsync(OnlineDocument was, DocumentEdit edit, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<OnlineDocument>(HttpMethod.Put, $"v1/documents/{was.Id}", edit, ct: ct);
        if (answer.Ok) RaiseChanged([.. was.Subjects.Union(edit.Subjects)]);
        return answer;
    }

    /// <summary>Every article this character has written, and every page elsewhere they have listed, newest first.</summary>
    public async Task<OnlineAnswer<IReadOnlyList<ListedDocument>>> MyArticlesAsync(CancellationToken ct = default)
    {
        var mine = await AllOfAsync(new DocumentQuery(Mine: true), ct);
        return mine.Value is { } all ? new([.. all.Where(d => d.Type is OnlineDocumentType.Article or OnlineDocumentType.Link)]) : mine;
    }

    /// <summary>Everything in the folders, for the tree they are browsed in.</summary>
    public Task<OnlineAnswer<IReadOnlyList<ListedDocument>>> BrowsableAsync(CancellationToken ct = default) =>
        AllOfAsync(new DocumentQuery(Browsable: true), ct);

    private async Task<OnlineAnswer<IReadOnlyList<ListedDocument>>> AllOfAsync(DocumentQuery query, CancellationToken ct)
    {
        const int mostPages = 40;
        var mine = new List<ListedDocument>();
        string? cursor = null;
        for (var page = 0; page < mostPages; page++)
        {
            var answer = await DocumentsAsync(query with { Cursor = cursor }, ct);
            if (answer.Value is not { } read) return new(null, answer.Error, answer.Code);
            mine.AddRange(read.Documents);
            if ((cursor = read.NextCursor) is null) break;
        }
        return new(mine);
    }

    /// <summary>Links one of this character's documents to a subject as well, and changes nothing else of it.</summary>
    public async Task<OnlineAnswer<OnlineDocument>> LinkAsync(string id, OnlineSubject subject, CancellationToken ct = default)
    {
        // A change is sent whole, so the document is read first.
        var read = await DocumentAsync(id, ct);
        if (read.Value is not { } d || d.Subjects.Contains(subject)) return read;
        return await EditDocumentAsync(d, new DocumentEdit(d.Title, d.Body, d.Tags, [.. d.Subjects, subject], d.Version, d.Url), ct);
    }

    public async Task<OnlineAnswer<RemovedAnswer>> RemoveDocumentAsync(OnlineDocument document, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<RemovedAnswer>(HttpMethod.Delete, $"v1/documents/{document.Id}", ct: ct);
        if (answer.Ok) RaiseChanged(document.Subjects);
        return answer;
    }

    /// <summary>Puts a document in a folder, or with null takes it out of them. What it says does not change.</summary>
    public async Task<OnlineAnswer<OnlineDocument>> MoveAsync(OnlineDocument document, string? folderId, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<OnlineDocument>(HttpMethod.Put, $"v1/documents/{document.Id}/folder", new DocumentMove(folderId), ct: ct);
        if (answer.Ok) RaiseChanged(document.Subjects);
        return answer;
    }

    /// <summary>Gives a link the icon it is listed with: a small PNG in base64.</summary>
    public async Task<OnlineAnswer<OnlineDocument>> SetIconAsync(string id, string? icon, CancellationToken ct = default)
    {
        var answer = await online.CallAsync<OnlineDocument>(HttpMethod.Put, $"v1/documents/{id}/icon", new LinkIcon(icon), ct: ct);
        if (answer.Value is { } document) RaiseChanged(document.Subjects);
        return answer;
    }

    // ── Folders and groups ───────────────────────────────────────────────────

    public Task<OnlineAnswer<FolderList>> FoldersAsync(CancellationToken ct = default) =>
        online.CallAsync<FolderList>(HttpMethod.Get, "v1/folders", ct: ct);

    /// <summary>Makes a folder, or with an id changes one. Admins only, as are the rest of these.</summary>
    public async Task<OnlineAnswer<OnlineFolder>> SaveFolderAsync(string? id, FolderSet folder, CancellationToken ct = default) =>
        Told(await online.CallAsync<OnlineFolder>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "v1/folders" : $"v1/folders/{id}", folder, ct: ct));

    /// <summary>Deletes an empty folder. One with anything in it is refused.</summary>
    public async Task<OnlineAnswer<RemovedAnswer>> RemoveFolderAsync(string id, CancellationToken ct = default) =>
        Told(await online.CallAsync<RemovedAnswer>(HttpMethod.Delete, $"v1/folders/{id}", ct: ct));

    public Task<OnlineAnswer<GroupList>> GroupsAsync(CancellationToken ct = default) =>
        online.CallAsync<GroupList>(HttpMethod.Get, "v1/groups", ct: ct);

    public Task<OnlineAnswer<OnlineGroup>> SaveGroupAsync(string? id, GroupSet group, CancellationToken ct = default) =>
        online.CallAsync<OnlineGroup>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "v1/groups" : $"v1/groups/{id}", group, ct: ct);

    public Task<OnlineAnswer<RemovedAnswer>> RemoveGroupAsync(string id, CancellationToken ct = default) =>
        online.CallAsync<RemovedAnswer>(HttpMethod.Delete, $"v1/groups/{id}", ct: ct);

    private OnlineAnswer<T> Told<T>(OnlineAnswer<T> answer) where T : class
    {
        if (answer.Ok) Changed?.Invoke([]);
        return answer;
    }

    // ── Everything of mine, and reports ──────────────────────────────────────

    /// <summary>Removes everything this character has posted.</summary>
    public async Task<OnlineAnswer<RemovedAnswer>> RemoveAllMineAsync(CancellationToken ct = default)
    {
        var answer = await online.CallAsync<RemovedAnswer>(HttpMethod.Delete, "v1/content/mine", ct: ct);
        if (answer.Ok)
        {
            lock (_countsLock) _counts.Clear();
            Changed?.Invoke([]);
        }
        return answer;
    }

    /// <summary>Tells whoever runs the service that something is wrong with a comment or document.</summary>
    public Task<OnlineAnswer<ReportedAnswer>> ReportAsync(string id, string reason, string note = "", CancellationToken ct = default) =>
        online.CallAsync<ReportedAnswer>(HttpMethod.Post, $"v1/content/{id}/report", new ReportRequest(reason, note), ct: ct);

    private static string Query(params (string Name, string? Value)[] parts)
    {
        var given = parts.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}");
        var query = string.Join('&', given);
        return query.Length == 0 ? "" : "?" + query;
    }
}
