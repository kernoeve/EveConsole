using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One of the things a panel can show the comments of, where there is more than one: a system, and the
/// constellation and region it is in.</summary>
public sealed class CommunityScopeVm(OnlineSubject subject, string name, Action<CommunityScopeVm> choose) : ReactiveObject
{
    public OnlineSubject Subject { get; } = subject;
    public string Name { get; } = name;
    public string Kind { get; } = SubjectNames.KindOf(subject.Kind);
    public ReactiveCommand<CommunityScopeVm, Unit> ChooseCommand { get; } = ReactiveCommand.Create<CommunityScopeVm>(choose);

    private int _count;
    public int Count
    {
        get => _count;
        set { this.RaiseAndSetIfChanged(ref _count, value); this.RaisePropertyChanged(nameof(CountText)); this.RaisePropertyChanged(nameof(HasCount)); }
    }
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
    public bool HasCount => Count > 0;

    private bool _isChosen;
    public bool IsChosen { get => _isChosen; set => this.RaiseAndSetIfChanged(ref _isChosen, value); }
}

/// <summary>One of the servers signed in to, where there is more than one, with how much it has on what is shown.</summary>
public sealed class CommunityServerVm(ServerConnection on, Action<CommunityServerVm> choose) : ReactiveObject
{
    public ServerConnection On { get; } = on;
    public string Name { get; } = ServerChoices.Label(on.Server);
    public ReactiveCommand<CommunityServerVm, Unit> ChooseCommand { get; } = ReactiveCommand.Create<CommunityServerVm>(choose);

    private int _count;
    public int Count
    {
        get => _count;
        set { this.RaiseAndSetIfChanged(ref _count, value); this.RaisePropertyChanged(nameof(CountText)); this.RaisePropertyChanged(nameof(HasCount)); }
    }
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
    public bool HasCount => Count > 0;

    private bool _isChosen;
    public bool IsChosen { get => _isChosen; set => this.RaiseAndSetIfChanged(ref _isChosen, value); }
}

/// <summary>
/// The comments on one thing, an item, a system or a station, and what has been shared about it. A
/// screen that shows such a thing has one of these on a tab, and says what it is showing.
///
/// <para>⚠️ One server at a time, where the user is signed in to several, so it is never in doubt where
/// a comment goes or who can read it. The counts are of them all.</para>
///
/// <para>Its title carries how many there are, read once for every item at a time. The comments
/// themselves are asked for only while the tab is open.</para>
/// </summary>
public sealed class CommunityPanelViewModel : ReactiveObject
{
    public const int LongestComment = 2000;

    private readonly OnlineServers _servers;

    // What was typed and not yet posted, for each thing on each server: moving to another and back keeps
    // it, and what was meant for one server is never in the box for the next.
    private readonly Dictionary<(string Server, OnlineSubject Subject), string> _drafts = [];

    private OnlineSubject? _subject;
    private ServerConnection? _on;
    private string? _next;
    private bool _open;
    private int _shown;   // Goes up with each load, so an answer for what was shown before is dropped.

    public CommunityPanelViewModel(OnlineServers servers)
    {
        _servers = servers;

        PostCommand     = ReactiveCommand.CreateFromTask(PostAsync, this.WhenAnyValue(x => x.CanPost));
        LoadMoreCommand = ReactiveCommand.CreateFromTask(LoadMoreAsync);
        RefreshCommand  = ReactiveCommand.CreateFromTask(LoadAsync);
        SetUpCommand    = ReactiveCommand.Create(EntityNavigator.Instance.OnlineSettings);
        WriteCommand    = ReactiveCommand.Create(() => Write(OnlineDocumentType.Article));
        AddLinkCommand  = ReactiveCommand.Create(() => Write(OnlineDocumentType.Link));
        LinkCommand     = ReactiveCommand.CreateFromTask(LinkAsync);
    }

    public ReactiveCommand<Unit, Unit> PostCommand     { get; }
    public ReactiveCommand<Unit, Unit> LoadMoreCommand { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand  { get; }
    public ReactiveCommand<Unit, Unit> SetUpCommand    { get; }
    public ReactiveCommand<Unit, Unit> WriteCommand    { get; }
    public ReactiveCommand<Unit, Unit> AddLinkCommand  { get; }
    public ReactiveCommand<Unit, Unit> LinkCommand     { get; }

    private void Write(string type)
    {
        if (_subject is { } about) EntityNavigator.Instance.Share(new NewDocument(type, "", "", [], [about]), _on);
    }

    /// <summary>Asks a yes or no, and why something is reported. Set by the view.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }
    public Func<string, Task<ReportRequest?>>? AskReport { get; set; }

    /// <summary>Asks which of the user's articles to link to the thing named. Set by the view.</summary>
    public Func<IReadOnlyList<DocumentRowVm>, string, Task<DocumentRowVm?>>? AskArticle { get; set; }

    public ObservableCollection<CommentRowVm> Comments { get; } = [];
    public ObservableCollection<DocumentRowVm> Documents { get; } = [];
    public bool HasDocuments => Documents.Count > 0;

    private string _title = CommunityText.TabCommunity;
    /// <summary>The tab's heading, with how many comments and documents there are.</summary>
    public string Title { get => _title; private set => this.RaiseAndSetIfChanged(ref _title, value); }

    private string _heading = "";
    public string Heading { get => _heading; private set => this.RaiseAndSetIfChanged(ref _heading, value); }

    private bool _isSignedOut;
    public bool IsSignedOut { get => _isSignedOut; private set { this.RaiseAndSetIfChanged(ref _isSignedOut, value); this.RaisePropertyChanged(nameof(IsSignedIn)); } }
    public bool IsSignedIn => !IsSignedOut;

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _hasMore;
    public bool HasMore { get => _hasMore; private set => this.RaiseAndSetIfChanged(ref _hasMore, value); }

    private string _draft = "";
    public string Draft
    {
        get => _draft;
        set
        {
            this.RaiseAndSetIfChanged(ref _draft, value ?? "");
            if (DraftKey is { } key) _drafts[key] = _draft;
            this.RaisePropertyChanged(nameof(DraftLeft));
            this.RaisePropertyChanged(nameof(CanPost));
        }
    }

    /// <summary>How many more characters fit.</summary>
    public string DraftLeft => (LongestComment - Draft.Trim().Length).ToString("N0", CultureInfo.CurrentCulture);

    private bool _posting;
    public bool CanPost => !_posting && Draft.Trim().Length is > 0 and <= LongestComment;

    private (string, OnlineSubject)? DraftKey => _on is { } on && _subject is { } about ? (on.Server.Address, about) : null;

    // ── Which server ─────────────────────────────────────────────────────────

    public ObservableCollection<CommunityServerVm> Servers { get; } = [];
    public bool HasServers => Servers.Count > 1;

    /// <summary>Who can read what is posted from here.</summary>
    public string ReadersNote => ServerChoices.ReadersOf(_on?.Server);

    private async Task ListServersAsync()
    {
        var there = await _servers.SignedInAsync();
        if (there.SequenceEqual(Servers.Select(s => s.On))) return;

        Servers.Clear();
        foreach (var s in there) Servers.Add(new CommunityServerVm(s, Choose));
        this.RaisePropertyChanged(nameof(HasServers));
        Take((Servers.FirstOrDefault(s => s.On.Server.Address == _on?.Server.Address) ?? Servers.FirstOrDefault())?.On);
    }

    private void Choose(CommunityServerVm server)
    {
        if (server.On == _on) return;
        Take(server.On);
        Clear();
        _ = LoadAsync();
    }

    private void Take(ServerConnection? on)
    {
        _on = on;
        foreach (var s in Servers) s.IsChosen = s.On == on;
        Draft = DraftKey is { } key ? _drafts.GetValueOrDefault(key, "") : "";
        this.RaisePropertyChanged(nameof(ReadersNote));
    }

    // ── What it is about ─────────────────────────────────────────────────────

    /// <summary>What can be chosen between; the first is what the screen itself is about.</summary>
    public ObservableCollection<CommunityScopeVm> Scopes { get; } = [];
    public bool HasScopes => Scopes.Count > 1;

    /// <summary>Turns to another thing that is part of larger ones, which can be chosen here instead.</summary>
    public void Show(IReadOnlyList<(OnlineSubject Subject, string Name)> scopes)
    {
        // The same again, as a screen that reads itself anew says: what was chosen stays.
        if (scopes.Select(s => s.Subject).SequenceEqual(Scopes.Select(s => s.Subject))) return;

        Scopes.Clear();
        foreach (var (subject, name) in scopes) Scopes.Add(new CommunityScopeVm(subject, name, Choose));
        this.RaisePropertyChanged(nameof(HasScopes));
        if (Scopes.Count == 0) Turn(null, "");
        else Choose(Scopes[0]);
    }

    /// <summary>Turns to another thing, or to none.</summary>
    public void Show(OnlineSubject? subject, string name) => Show(subject is null ? [] : [(subject, name)]);

    private void Choose(CommunityScopeVm scope)
    {
        foreach (var s in Scopes) s.IsChosen = s == scope;
        Turn(scope.Subject, scope.Name);
    }

    private void Turn(OnlineSubject? subject, string name)
    {
        Heading = name;
        if (subject == _subject) return;

        _subject = subject;
        _shown++;
        Clear();
        if (Scopes.Count == 0 || Scopes[0].Subject == subject) Title = CommunityText.TabCommunity;
        Draft = DraftKey is { } key ? _drafts.GetValueOrDefault(key, "") : "";

        _ = CountAsync();
        if (_open) _ = LoadAsync();
    }

    /// <summary>The tab came on screen: reads the comments, and follows changes while it is there.</summary>
    public void Opened()
    {
        if (_open) return;
        _open = true;
        _servers.ContentChanged += OnChanged;
        _servers.Changed        += OnServersChanged;
        _ = LoadAsync();
    }

    public void Closed()
    {
        if (!_open) return;
        _open = false;
        _servers.ContentChanged -= OnChanged;
        _servers.Changed        -= OnServersChanged;
    }

    private void OnServersChanged() => OnUi.Post(() => { _ = CountAsync(); _ = LoadAsync(); });

    // Something was posted or removed, from this panel or another: none named means anything may have been.
    private void OnChanged(ServerConnection on, IReadOnlyList<OnlineSubject> subjects) => OnUi.Post(() =>
    {
        if (subjects.Count > 0 && !Scopes.Any(s => subjects.Contains(s.Subject))) return;
        _ = CountAsync();
        if (on == _on && _subject is not null && (subjects.Count == 0 || subjects.Contains(_subject))) _ = LoadAsync();
    });

    private void Clear()
    {
        Comments.Clear();
        Documents.Clear();
        this.RaisePropertyChanged(nameof(HasDocuments));
        _next = null;
        HasMore = false;
        Status = "";
    }

    private async Task CountAsync()
    {
        await ListServersAsync();
        var servers = Servers.ToList();
        foreach (var scope in Scopes.ToList())
        {
            var counts = await Task.WhenAll(servers.Select(s => s.On.Community.CountAsync(scope.Subject)));
            if (!Scopes.Contains(scope)) return;
            scope.Count = counts.Sum(c => c?.Total ?? 0);
            if (scope.Subject == _subject)
                foreach (var (server, count) in servers.Zip(counts)) server.Count = count?.Total ?? 0;

            // The tab's own: how much there is on the region is no news on every system in it.
            if (scope == Scopes[0])
                Title = scope.HasCount ? string.Format(CultureInfo.CurrentCulture, CommunityText.TabCommunityCount, scope.Count) : CommunityText.TabCommunity;
        }
    }

    private async Task LoadAsync()
    {
        if (_subject is not { } about) return;
        var mine = ++_shown;

        await ListServersAsync();
        if (mine != _shown) return;
        IsSignedOut = _on is null;
        if (_on is not { } on) { Clear(); return; }

        if (Comments.Count == 0) Status = CommonText.Loading;
        var asked = (Comments: on.Community.CommentsAsync(about), Documents: on.Community.DocumentsAsync(new DocumentQuery(Subject: about)));
        var comments  = await asked.Comments;
        var documents = await asked.Documents;
        if (mine != _shown) return;

        // The key was refused just now, which signs this database out and loads this again.
        if (comments.Code == OnlineServices.NotSignedIn) { Clear(); return; }

        Clear();
        if (comments.Value is not { } page) { Status = comments.Error ?? ""; return; }

        foreach (var c in page.Comments) Comments.Add(Row(c));
        foreach (var d in documents.Value?.Documents ?? []) Documents.Add(new DocumentRowVm(on, d));
        this.RaisePropertyChanged(nameof(HasDocuments));
        SetNext(page.NextCursor);
        Status = documents.Error ?? (Comments.Count == 0 ? CommunityText.NoComments : "");
    }

    private void SetNext(string? cursor)
    {
        _next = cursor;
        HasMore = cursor is not null;
    }

    private async Task LoadMoreAsync()
    {
        if (_subject is not { } about || _next is not { } cursor || _on is not { } on) return;
        var mine = _shown;
        var answer = await on.Community.CommentsAsync(about, cursor);
        if (mine != _shown) return;
        if (answer.Value is not { } page) { Status = answer.Error ?? ""; return; }
        foreach (var c in page.Comments) Comments.Add(Row(c));
        SetNext(page.NextCursor);
    }

    // ── Doing something ──────────────────────────────────────────────────────

    private CommentRowVm Row(OnlineComment comment) =>
        new(comment, SaveEditAsync, RemoveAsync, ReportAsync, now => new ReactionsViewModel(now.Id, now.Reactions, () => _on?.Community, said => Status = said));

    private async Task PostAsync()
    {
        if (_subject is not { } about || _on is not { } on || DraftKey is not { } key) return;
        SetPosting(true);
        try
        {
            var answer = await on.Community.PostCommentAsync(about, Draft.Trim());
            if (!answer.Ok) { if (key == DraftKey) Status = answer.Error ?? ""; return; }

            // Posted: gone from where it was typed, wherever the panel has since turned to.
            _drafts.Remove(key);
            if (key == DraftKey) Draft = "";
        }
        finally { SetPosting(false); }
    }

    /// <summary>Links an article the user has already written to this too.</summary>
    private async Task LinkAsync()
    {
        if (_subject is not { } about || _on is not { } on || AskArticle is null) return;
        var name = Heading;
        var mine = await on.Community.MyArticlesAsync();
        if (about != _subject || on != _on) return;
        if (mine.Value is not { } articles) { Status = mine.Error ?? ""; return; }

        List<DocumentRowVm> offered = [.. articles.Where(a => !a.Subjects.Contains(about) && a.Subjects.Count < CommunityService.MostSubjects).Select(a => new DocumentRowVm(on, a))];
        if (offered.Count == 0) { Status = CommunityText.NoArticlesToLink; return; }
        if (await AskArticle(offered, name) is not { } chosen) return;

        var answer = await on.Community.LinkAsync(chosen.Document.Id, about);
        if (!answer.Ok && about == _subject) Status = answer.Error ?? "";
    }

    private void SetPosting(bool posting)
    {
        _posting = posting;
        this.RaisePropertyChanged(nameof(CanPost));
    }

    private async Task SaveEditAsync(CommentRowVm row, string text)
    {
        if (_on is not { } on) return;
        var answer = await on.Community.EditCommentAsync(row.Comment.Id, text);
        if (answer.Value is { } saved) row.Take(saved);
        else Status = answer.Error ?? "";
    }

    private async Task RemoveAsync(CommentRowVm row)
    {
        if (_on is not { } on || Confirm is null || !await Confirm(CommunityText.ConfirmDeleteComment)) return;
        var answer = await on.Community.RemoveCommentAsync(row.Comment);
        if (!answer.Ok) Status = answer.Error ?? "";
    }

    private async Task ReportAsync(CommentRowVm row)
    {
        if (_on is not { } on || AskReport is null || await AskReport(row.Comment.Author.Name) is not { } report) return;
        var answer = await on.Community.ReportAsync(row.Comment.Id, report.Reason, report.Note);
        Status = answer.Ok ? CommunityText.ReportSent : answer.Error ?? "";
    }
}

/// <summary>One comment.</summary>
public sealed class CommentRowVm : ReactiveObject
{
    public CommentRowVm(OnlineComment comment, Func<CommentRowVm, string, Task> save, Func<CommentRowVm, Task> remove, Func<CommentRowVm, Task> report, Func<OnlineComment, ReactionsViewModel> reactions)
    {
        Comment    = comment;
        _reactions = reactions(comment);
        _reactionsOf = reactions;

        EditCommand   = ReactiveCommand.Create(() => { EditText = Comment.Body; IsEditing = true; });
        CancelCommand = ReactiveCommand.Create(() => { IsEditing = false; });
        SaveCommand   = ReactiveCommand.CreateFromTask(() => save(this, EditText.Trim()),
            this.WhenAnyValue(x => x.EditText, text => text.Trim().Length is > 0 and <= CommunityPanelViewModel.LongestComment));
        DeleteCommand = ReactiveCommand.CreateFromTask(() => remove(this));
        ReportCommand = ReactiveCommand.CreateFromTask(() => report(this));
        AuthorCommand = ReactiveCommand.Create(() => EntityNavigator.Instance.Entity(EntityKind.Pilot, Comment.Author.Id));

        _ = LoadPortraitAsync();
    }

    public OnlineComment Comment { get; private set; }

    private readonly Func<OnlineComment, ReactionsViewModel> _reactionsOf;
    private ReactionsViewModel _reactions;
    public ReactionsViewModel Reactions { get => _reactions; private set => this.RaiseAndSetIfChanged(ref _reactions, value); }

    public ReactiveCommand<Unit, Unit> EditCommand   { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
    public ReactiveCommand<Unit, Unit> SaveCommand   { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> ReportCommand { get; }
    public ReactiveCommand<Unit, Unit> AuthorCommand { get; }

    public string Author => Comment.Author.Name;
    public string Body   => Comment.Body;
    public bool   IsMine => Comment.Mine;

    public string When => Comment.EditedAt is null
        ? CommunityDates.Shown(Comment.CreatedAt)
        : string.Format(CultureInfo.CurrentCulture, CommunityText.WhenEdited, CommunityDates.Shown(Comment.CreatedAt));

    private bool _isEditing;
    public bool IsEditing { get => _isEditing; private set => this.RaiseAndSetIfChanged(ref _isEditing, value); }

    private string _editText = "";
    public string EditText { get => _editText; set => this.RaiseAndSetIfChanged(ref _editText, value ?? ""); }

    private Bitmap? _portrait;
    public Bitmap? Portrait { get => _portrait; private set => this.RaiseAndSetIfChanged(ref _portrait, value); }

    /// <summary>The comment as it was saved.</summary>
    public void Take(OnlineComment saved)
    {
        Comment = saved;
        Reactions = _reactionsOf(saved);
        IsEditing = false;
        this.RaisePropertyChanged(nameof(Body));
        this.RaisePropertyChanged(nameof(When));
    }

    private async Task LoadPortraitAsync() =>
        Portrait = await EveImageCache.GetAsync($"https://images.evetech.net/characters/{Comment.Author.Id}/portrait?size=64");
}

/// <summary>One shared article, fit or layout, in a list.</summary>
public sealed partial class DocumentRowVm
{
    public DocumentRowVm(ServerConnection on, ListedDocument document)
    {
        On          = on;
        Document    = document;
        OpenCommand = ReactiveCommand.Create(() => EntityNavigator.Instance.Document(OnlineServers.Reference(On.Server, Document.Id)));
    }

    public ServerConnection On { get; }

    public ListedDocument Document { get; }
    public ReactiveCommand<Unit, Unit> OpenCommand { get; }

    public string Title   => Document.Title;
    public string Kind    => KindOf(Document.Type);
    /// <summary>The icon of the site a link goes to, when it has one.</summary>
    public Bitmap? Icon    => LinkIcons.Picture(Document.Icon);
    public bool    HasIcon => Icon is not null;
    public string Excerpt => Document.Type switch
    {
        OnlineDocumentType.Article => Plain(Document.Excerpt),
        OnlineDocumentType.Link    => Document.Excerpt,
        _                          => "",
    };
    public bool   HasExcerpt => Excerpt.Length > 0;

    /// <summary>An article's start as plain words: a list shows it without its Markdown marks.</summary>
    private static string Plain(string markdown)
    {
        var text = LinkMark().Replace(markdown, "$1");
        text = ChatRich.FromMarkdown(text, article: true).Text;
        text = LineMark().Replace(text, "");
        text = WordMark().Replace(text, "");
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // The last may be cut short by where the excerpt ends.
    [GeneratedRegex(@"!?\[([^\]\n]*)\](?:\([^)\n]*(?:\)|$)|$)")]
    private static partial Regex LinkMark();
    [GeneratedRegex(@"^[ \t]*(?:#{1,6}|>|[-*+•▎☐☑]|\d+\.)[ \t]+|^[ \t]*[-*_|:─ ]{3,}[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex LineMark();
    [GeneratedRegex(@"\*{1,3}|`+|~~|\|")]
    private static partial Regex WordMark();
    public string Byline  => string.Format(CultureInfo.CurrentCulture, CommunityText.Byline, Document.Author.Name, CommunityDates.Shown(Document.UpdatedAt));

    internal static string KindOf(string type) => type switch
    {
        OnlineDocumentType.Article => CommunityText.KindArticle,
        OnlineDocumentType.Fit     => CommunityText.KindFit,
        OnlineDocumentType.Layout  => CommunityText.KindLayout,
        OnlineDocumentType.Link    => CommunityText.KindLink,
        _                          => type,
    };
}

internal static class CommunityDates
{
    public static string Shown(DateTimeOffset at) => at.ToLocalTime().ToString(CommonText.DateTimeFull, CultureInfo.CurrentCulture);
}
