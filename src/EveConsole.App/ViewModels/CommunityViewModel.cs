using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.Services.Online;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>A thing a document is about, as a link to it.</summary>
public sealed class SubjectVm(OnlineSubject subject, SubjectName name)
{
    public OnlineSubject Subject { get; } = subject;
    public string Name { get; } = name.Shown;
    public ReactiveCommand<Unit, Unit> OpenCommand { get; } = ReactiveCommand.Create(() => Open(subject, name.English));

    private static void Open(OnlineSubject subject, string english)
    {
        var nav = EntityNavigator.Instance;
        switch (subject.Kind)
        {
            case OnlineSubject.Type:    nav.Item((int)subject.Id); break;
            case OnlineSubject.System:  nav.System((int)subject.Id); break;
            case OnlineSubject.Region:  nav.Region((int)subject.Id); break;
            case OnlineSubject.Station: nav.Entity(EntityKind.Station, subject.Id); break;
            case OnlineSubject.Constellation: nav.Constellation(english); break;
        }
    }
}

/// <summary>A link of the document being written, which can be taken off again.</summary>
public sealed class EditSubjectVm(OnlineSubject subject, string name, bool canRemove, Action<OnlineSubject> remove)
{
    public OnlineSubject Subject { get; } = subject;
    public string Name { get; } = name;
    public string Kind { get; } = SubjectNames.KindOf(subject.Kind);
    public bool CanRemove { get; } = canRemove;
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; } = ReactiveCommand.Create(() => remove(subject));
}

/// <summary>
/// The Community tool: the articles, fits and layouts everybody has shared, one of them read, and the
/// user's own written and changed.
///
/// <para>⚠️ What it reads was written by strangers. An article is drawn as text, its links ask before
/// they open, and it loads no pictures; a fit or a layout does nothing until the user takes it.</para>
/// </summary>
public sealed class CommunityViewModel : ReactiveObject
{
    public const int LongestArticle = 50_000;

    private readonly CommunityService _community;
    private readonly SubjectNames _names;

    private bool _open;
    private int _listed;    // Goes up with each load of the list, and of the document read:
    private int _reading;   // an answer to an earlier one is dropped.
    private string? _next;

    public CommunityViewModel(CommunityService community, SubjectNames names)
    {
        _community = community;
        _names     = names;
        _kind      = Kinds[0];

        RefreshCommand  = ReactiveCommand.CreateFromTask(LoadAsync);
        LoadMoreCommand = ReactiveCommand.CreateFromTask(LoadMoreAsync);
        SetUpCommand    = ReactiveCommand.Create(EntityNavigator.Instance.OnlineSettings);
        WriteCommand    = ReactiveCommand.CreateFromTask(() => ShareAsync(new NewDocument(OnlineDocumentType.Article, "", "", [], [])));
        TakeCommand     = ReactiveCommand.Create(Take);
        EditCommand     = ReactiveCommand.CreateFromTask(EditAsync);
        DeleteCommand   = ReactiveCommand.CreateFromTask(DeleteAsync);
        ReportCommand   = ReactiveCommand.CreateFromTask(ReportAsync);
        PublishCommand  = ReactiveCommand.CreateFromTask(PublishAsync, this.WhenAnyValue(x => x.CanPublish));
        CancelCommand   = ReactiveCommand.CreateFromTask(CancelAsync);

        // ⚠️ Throttled: a search asks the service, which counts what each character asks.
        this.WhenAnyValue(x => x.Search).Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(500), RxSchedulers.MainThreadScheduler)
            .Subscribe(text => { if (_open) _ = LoadAsync(); });
    }

    public ReactiveCommand<Unit, Unit> RefreshCommand  { get; }
    public ReactiveCommand<Unit, Unit> LoadMoreCommand { get; }
    public ReactiveCommand<Unit, Unit> SetUpCommand    { get; }
    public ReactiveCommand<Unit, Unit> WriteCommand    { get; }
    public ReactiveCommand<Unit, Unit> TakeCommand     { get; }
    public ReactiveCommand<Unit, Unit> EditCommand     { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand   { get; }
    public ReactiveCommand<Unit, Unit> ReportCommand   { get; }
    public ReactiveCommand<Unit, Unit> PublishCommand  { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand   { get; }

    /// <summary>Asks a yes or no, and why something is reported. Set by the view.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }
    public Func<string, Task<ReportRequest?>>? AskReport { get; set; }

    // ── The list ─────────────────────────────────────────────────────────────

    public static IReadOnlyList<Choice<string>> Kinds { get; } =
    [
        new("",                         CommunityText.FilterAll),
        new(OnlineDocumentType.Article, CommunityText.FilterArticles),
        new(OnlineDocumentType.Fit,     CommunityText.FilterFits),
        new(OnlineDocumentType.Layout,  CommunityText.FilterLayouts),
    ];

    public ObservableCollection<DocumentRowVm> Documents { get; } = [];

    private Choice<string> _kind;
    public Choice<string> Kind
    {
        get => _kind;
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null || value == _kind) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _kind, value);
            if (_open) _ = LoadAsync();
        }
    }

    private bool _mineOnly;
    public bool MineOnly
    {
        get => _mineOnly;
        set
        {
            if (value == _mineOnly) return;
            this.RaiseAndSetIfChanged(ref _mineOnly, value);
            if (_open) _ = LoadAsync();
        }
    }

    private string _search = "";
    public string Search { get => _search; set => this.RaiseAndSetIfChanged(ref _search, value ?? ""); }

    private DocumentRowVm? _selected;
    public DocumentRowVm? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            if (value is not null && value.Document.Id != Document?.Id) _ = ReadAsync(value.Document.Id);
        }
    }

    private bool _isSignedOut;
    public bool IsSignedOut { get => _isSignedOut; private set { this.RaiseAndSetIfChanged(ref _isSignedOut, value); this.RaisePropertyChanged(nameof(IsSignedIn)); } }
    public bool IsSignedIn => !IsSignedOut;

    private bool _hasMore;
    public bool HasMore { get => _hasMore; private set => this.RaiseAndSetIfChanged(ref _hasMore, value); }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    public void Opened()
    {
        if (_open) return;
        _open = true;
        _community.Changed        += OnChanged;
        _community.AccountChanged += OnAccountChanged;
        _ = LoadAsync();
    }

    public void Closed()
    {
        if (!_open) return;
        _open = false;
        _community.Changed        -= OnChanged;
        _community.AccountChanged -= OnAccountChanged;
    }

    private void OnAccountChanged() => OnUi.Post(() => _ = LoadAsync());
    private void OnChanged(IReadOnlyList<OnlineSubject> subjects) => OnUi.Post(() => _ = LoadAsync());

    private DocumentQuery Query(string? cursor = null) =>
        new(Type: Kind.Value.Length == 0 ? null : Kind.Value, Mine: MineOnly, Text: Search.Trim(), Cursor: cursor);

    private async Task LoadAsync()
    {
        var mine = ++_listed;
        IsSignedOut = await _community.AccountAsync() is null;
        if (mine != _listed) return;
        if (IsSignedOut)
        {
            Documents.Clear();
            SetNext(null);
            if (!IsEditing) Show(null);
            Status = "";
            return;
        }

        if (Documents.Count == 0) Status = CommonText.Loading;
        var answer = await _community.DocumentsAsync(Query());
        if (mine != _listed) return;
        if (answer.Code == OnlineServices.NotSignedIn) IsSignedOut = true;

        Documents.Clear();
        foreach (var d in answer.Value?.Documents ?? []) Documents.Add(new DocumentRowVm(d));
        SetNext(answer.Value?.NextCursor);
        Status = answer.Error ?? (Documents.Count == 0 ? CommunityText.NoDocuments : "");
        Selected = Documents.FirstOrDefault(d => d.Document.Id == Document?.Id);
    }

    private void SetNext(string? cursor)
    {
        _next = cursor;
        HasMore = cursor is not null;
    }

    private async Task LoadMoreAsync()
    {
        if (_next is not { } cursor) return;
        var mine = _listed;
        var answer = await _community.DocumentsAsync(Query(cursor));
        if (mine != _listed) return;
        if (answer.Value is not { } page) { Status = answer.Error ?? ""; return; }
        foreach (var d in page.Documents) Documents.Add(new DocumentRowVm(d));
        SetNext(page.NextCursor);
    }

    // ── The one being read ───────────────────────────────────────────────────

    public ObservableCollection<SubjectVm> Subjects { get; } = [];

    private OnlineDocument? _document;
    public OnlineDocument? Document { get => _document; private set => this.RaiseAndSetIfChanged(ref _document, value); }

    public bool   IsReading  => Document is not null && !IsEditing;
    public bool   IsNothing  => Document is null && !IsEditing && !IsSignedOut;
    public bool   IsMine     => Document?.Mine == true;
    public bool   IsNotMine  => Document?.Mine == false;
    public string Title      => Document?.Title ?? "";
    public string Byline     => Document is not { } d ? "" : string.Format(CultureInfo.CurrentCulture, CommunityText.KindAndByline,
        DocumentRowVm.KindOf(d.Type), string.Format(CultureInfo.CurrentCulture, CommunityText.Byline, d.Author.Name, CommunityDates.Shown(d.UpdatedAt)));
    public string TagsLine   => string.Join(CommonText.ListSeparator, Document?.Tags ?? []);
    public bool   HasTags    => TagsLine.Length > 0;
    public string Article    => Document?.Type == OnlineDocumentType.Article ? Document.Body : "";
    public string FitText    => Document?.Type == OnlineDocumentType.Fit ? Document.Body : "";
    public bool   HasFitText => FitText.Length > 0;
    public bool   IsLayout   => Document?.Type == OnlineDocumentType.Layout;

    /// <summary>What a fit or a layout is taken with; a layout only where there are client layouts.</summary>
    public string TakeLabel => IsLayout ? CommunityText.AddLayout : CommunityText.OpenInFitting;
    public bool   CanTake   => HasFitText || (IsLayout && ClientLayoutService.IsSupported);

    /// <summary>Opens one, from a link elsewhere.</summary>
    public void Open(string id)
    {
        if (IsEditing) { Status = CommunityText.FinishEditing; return; }
        Selected = Documents.FirstOrDefault(d => d.Document.Id == id);
        if (Selected is null) _ = ReadAsync(id);
    }

    private async Task ReadAsync(string id)
    {
        var mine = ++_reading;
        var answer = await _community.DocumentAsync(id);
        if (mine != _reading || IsEditing) return;
        if (answer.Value is null) Status = answer.Error ?? "";
        await ShowAsync(answer.Value);
    }

    private async Task ShowAsync(OnlineDocument? document)
    {
        Show(document);
        if (document is null) return;
        var mine = _reading;
        var links = await LinksAsync(document.Subjects);
        if (mine != _reading || document != Document) return;
        foreach (var link in links) Subjects.Add(link);
    }

    private void Show(OnlineDocument? document)
    {
        Subjects.Clear();
        Document = document;
        RaiseReader();
    }

    private void RaiseReader()
    {
        foreach (var name in (string[])[nameof(IsReading), nameof(IsNothing), nameof(IsMine), nameof(IsNotMine), nameof(Title), nameof(Byline), nameof(TagsLine),
                     nameof(HasTags), nameof(Article), nameof(FitText), nameof(HasFitText), nameof(IsLayout), nameof(TakeLabel), nameof(CanTake)])
            this.RaisePropertyChanged(name);
    }

    private async Task<List<SubjectVm>> LinksAsync(IReadOnlyList<OnlineSubject> subjects)
    {
        var names = await _names.OfAsync(subjects);
        return [.. subjects.Where(names.ContainsKey).Select(s => new SubjectVm(s, names[s]))];
    }

    private void Take()
    {
        if (Document is not { } d) return;
        if (d.Type == OnlineDocumentType.Fit) EntityNavigator.Instance.Fit(d.Body);
        else if (d.Type == OnlineDocumentType.Layout) EntityNavigator.Instance.Layout(d.Body);
    }

    private async Task DeleteAsync()
    {
        if (Document is not { Mine: true } d || Confirm is null) return;
        if (!await Confirm(string.Format(CultureInfo.CurrentCulture, CommunityText.ConfirmDeleteDocument, d.Title))) return;
        var answer = await _community.RemoveDocumentAsync(d);
        if (!answer.Ok) { Status = answer.Error ?? ""; return; }
        if (Document?.Id == d.Id) Show(null);
    }

    private async Task ReportAsync()
    {
        if (Document is not { Mine: false } d || AskReport is null || await AskReport(d.Author.Name) is not { } report) return;
        var answer = await _community.ReportAsync(d.Id, report.Reason, report.Note);
        Status = answer.Ok ? CommunityText.ReportSent : answer.Error ?? "";
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    private string _editType = OnlineDocumentType.Article;
    private OnlineDocument? _editing;   // The one being changed, or null for a new one.
    private (string Title, string Tags, string Body) _before;
    private IReadOnlyList<OnlineSubject> _subjectsBefore = [];

    // ⚠️ Every subject, named or not: one this database cannot name still goes back with a change.
    private IReadOnlyList<OnlineSubject> _editSubjects = [];
    private int _named;   // Goes up each time the links are named, so an answer for an earlier set is dropped.

    /// <summary>What the document being written is linked to.</summary>
    public ObservableCollection<EditSubjectVm> EditSubjects { get; } = [];
    public bool CanLinkMore => _editSubjects.Count < CommunityService.MostSubjects;
    public string LinksFullNote { get; } = string.Format(CultureInfo.CurrentCulture, CommunityText.LinksFull, CommunityService.MostSubjects);

    private string _linkText = "";
    public string LinkText { get => _linkText; set => this.RaiseAndSetIfChanged(ref _linkText, value ?? ""); }

    /// <summary>What was picked from the box's list, or null while only something is typed.</summary>
    private FoundSubject? _linkPicked;
    public FoundSubject? LinkPicked { get => _linkPicked; set => this.RaiseAndSetIfChanged(ref _linkPicked, value); }

    public Func<string?, CancellationToken, Task<IEnumerable<object>>> LinkPopulator =>
        async (text, ct) => await _names.FindAsync(text, ct: ct);

    /// <summary>Links the document to what was picked, or to the first match of what was typed.</summary>
    public async Task AddLinkAsync()
    {
        var typed = LinkText.Trim();
        var found = LinkPicked ?? (await _names.FindAsync(typed)).FirstOrDefault();
        if (!IsEditing) return;
        if (found is null) { if (typed.Length > 0) EditStatus = string.Format(CultureInfo.CurrentCulture, CommunityText.LinkNotFound, typed); return; }
        LinkPicked = null;
        LinkText   = "";
        EditStatus = "";
        if (!CanLinkMore || _editSubjects.Contains(found.Subject)) return;
        await SetLinksAsync([.. _editSubjects, found.Subject]);
    }

    private void RemoveLink(OnlineSubject subject) => _ = SetLinksAsync([.. _editSubjects.Where(s => s != subject)]);

    private async Task SetLinksAsync(IReadOnlyList<OnlineSubject> subjects)
    {
        _editSubjects = subjects;
        this.RaisePropertyChanged(nameof(CanLinkMore));
        var mine = ++_named;
        var names = await _names.OfAsync(subjects);
        if (mine != _named) return;

        // A fit stays with its ship: that is where it is looked for.
        var ship = _editType == OnlineDocumentType.Fit ? subjects.FirstOrDefault(s => s.Kind == OnlineSubject.Type) : null;
        EditSubjects.Clear();
        foreach (var s in subjects)
            EditSubjects.Add(new EditSubjectVm(s, names.TryGetValue(s, out var name) ? name.Shown : s.ToString(), s != ship, RemoveLink));
    }

    private bool _isEditing;
    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isEditing, value);
            this.RaisePropertyChanged(nameof(CanPublish));
            RaiseReader();
        }
    }

    public bool   IsEditingArticle => _editType == OnlineDocumentType.Article;
    public bool   IsSharingFit     => _editType == OnlineDocumentType.Fit;
    public string EditHeading      => _editing is not null ? CommunityText.HeadingChange : _editType switch
    {
        OnlineDocumentType.Fit    => CommunityText.HeadingShareFit,
        OnlineDocumentType.Layout => CommunityText.HeadingShareLayout,
        _                         => CommunityText.HeadingWrite,
    };
    public string EditNote => _editType == OnlineDocumentType.Layout
        ? CommunityText.EverybodyNote + " " + CommunityText.LayoutNote
        : CommunityText.EverybodyNote;
    public string PublishLabel => _editing is null ? CommunityText.Publish : CommunityText.SaveChanges;

    private string _editTitle = "";
    public string EditTitle { get => _editTitle; set { this.RaiseAndSetIfChanged(ref _editTitle, value ?? ""); this.RaisePropertyChanged(nameof(CanPublish)); } }

    private string _editTags = "";
    public string EditTags { get => _editTags; set => this.RaiseAndSetIfChanged(ref _editTags, value ?? ""); }

    private string _editBody = "";
    public string EditBody { get => _editBody; set { this.RaiseAndSetIfChanged(ref _editBody, value ?? ""); this.RaisePropertyChanged(nameof(CanPublish)); } }

    private bool _isPreview;
    /// <summary>The article as it will be read, in place of the box it is written in.</summary>
    public bool IsPreview { get => _isPreview; set { this.RaiseAndSetIfChanged(ref _isPreview, value); this.RaisePropertyChanged(nameof(IsWritingBody)); } }
    public bool IsWritingBody => !IsPreview;

    private string _editStatus = "";
    public string EditStatus { get => _editStatus; private set => this.RaiseAndSetIfChanged(ref _editStatus, value); }

    private bool _publishing;
    public bool CanPublish => IsEditing && !_publishing && EditTitle.Trim().Length > 0 && EditBody.Trim().Length > 0;

    private bool IsChanged => _before != (EditTitle, EditTags, EditBody) || !_subjectsBefore.SequenceEqual(_editSubjects);

    /// <summary>Something to share, for the user to look over and publish: nothing is sent until they do.</summary>
    public async Task ShareAsync(NewDocument draft)
    {
        if (!await MayLeaveAsync()) return;
        await StartEditAsync(null, draft.Type, draft.Title, draft.Tags, draft.Body, draft.Subjects);
    }

    private async Task EditAsync()
    {
        if (Document is not { Mine: true } d) return;
        await StartEditAsync(d, d.Type, d.Title, d.Tags, d.Body, d.Subjects);
    }

    private async Task StartEditAsync(OnlineDocument? was, string type, string title, IReadOnlyList<string> tags, string body, IReadOnlyList<OnlineSubject> subjects)
    {
        _editing   = was;
        _editType  = type;
        EditTitle  = title;
        EditTags   = string.Join(CommonText.ListSeparator, tags);
        EditBody   = body;
        EditStatus = "";
        IsPreview  = false;
        _before    = (EditTitle, EditTags, EditBody);
        foreach (var name in (string[])[nameof(IsEditingArticle), nameof(IsSharingFit), nameof(EditHeading), nameof(EditNote), nameof(PublishLabel)])
            this.RaisePropertyChanged(name);
        LinkPicked = null;
        LinkText   = "";
        EditSubjects.Clear();
        _subjectsBefore = subjects;
        IsEditing = true;
        await SetLinksAsync(subjects);
    }

    private async Task PublishAsync()
    {
        SetPublishing(true);
        try
        {
            var tags     = EditTags.Split([',', '、', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var subjects = _editSubjects;
            var answer = _editing is { } was
                ? await _community.EditDocumentAsync(was, new DocumentEdit(EditTitle.Trim(), EditBody, tags, subjects, was.Version))
                : await _community.ShareAsync(new NewDocument(_editType, EditTitle.Trim(), EditBody, tags, subjects));

            if (answer.Value is not { } saved) { EditStatus = answer.Error ?? ""; return; }
            IsEditing = false;
            _reading++;
            await ShowAsync(saved);
        }
        finally { SetPublishing(false); }
    }

    private void SetPublishing(bool publishing)
    {
        _publishing = publishing;
        this.RaisePropertyChanged(nameof(CanPublish));
    }

    private async Task CancelAsync()
    {
        if (await MayLeaveAsync()) IsEditing = false;
    }

    /// <summary>Whether what is being written can go: nothing was, or the user says so.</summary>
    private async Task<bool> MayLeaveAsync() =>
        !IsEditing || !IsChanged || Confirm is null || await Confirm(CommunityText.ConfirmDiscard);
}
