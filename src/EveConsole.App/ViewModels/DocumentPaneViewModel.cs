using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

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

/// <summary>A folder to put something in, by its path; none has no id.</summary>
public sealed record FolderChoice(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// One shared document, read or written: the right-hand side of the Community and Articles tools.
///
/// <para>⚠️ What it reads was written by strangers. An article is drawn as text, its links ask before
/// they open, and it loads no pictures; a fit or a layout does nothing until the user takes it.</para>
/// </summary>
public sealed class DocumentPaneViewModel : ReactiveObject
{
    public const int LongestArticle = 50_000;

    private readonly OnlineServers _servers;
    private readonly SubjectNames _names;
    private int _reading;   // Goes up with each document read: an answer to an earlier one is dropped.

    public DocumentPaneViewModel(OnlineServers servers, SubjectNames names)
    {
        _servers = servers;
        _names   = names;

        TakeCommand     = ReactiveCommand.Create(Take);
        EditCommand     = ReactiveCommand.CreateFromTask(EditAsync);
        DeleteCommand   = ReactiveCommand.CreateFromTask(DeleteAsync);
        ReportCommand   = ReactiveCommand.CreateFromTask(ReportAsync);
        MoveCommand     = ReactiveCommand.CreateFromTask(MoveAsync);
        BrowserCommand  = ReactiveCommand.Create(() => { if (LinkAddress.Length > 0) EntityNavigator.Instance.OpenUrl?.Invoke(LinkAddress); });
        ShowPageCommand = ReactiveCommand.Create(ShowPage);
        PublishCommand  = ReactiveCommand.CreateFromTask(PublishAsync, this.WhenAnyValue(x => x.CanPublish));
        CancelCommand   = ReactiveCommand.CreateFromTask(CancelAsync);
    }

    public ReactiveCommand<Unit, Unit> TakeCommand     { get; }
    public ReactiveCommand<Unit, Unit> EditCommand     { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand   { get; }
    public ReactiveCommand<Unit, Unit> ReportCommand   { get; }
    public ReactiveCommand<Unit, Unit> MoveCommand     { get; }
    public ReactiveCommand<Unit, Unit> BrowserCommand  { get; }
    public ReactiveCommand<Unit, Unit> ShowPageCommand { get; }
    public ReactiveCommand<Unit, Unit> PublishCommand  { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand   { get; }

    /// <summary>Asks a yes or no, and why something is reported. Set by the view.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }
    public Func<string, Task<ReportRequest?>>? AskReport { get; set; }

    /// <summary>Asks for one of the folders given, the one it is in chosen. Set by the view.</summary>
    public Func<IReadOnlyList<FolderChoice>, string?, Task<FolderChoice?>>? AskFolder { get; set; }

    // ── The one being read ───────────────────────────────────────────────────

    public ObservableCollection<SubjectVm> Subjects { get; } = [];

    private OnlineDocument? _document;
    public OnlineDocument? Document { get => _document; private set => this.RaiseAndSetIfChanged(ref _document, value); }

    public bool   IsReading  => Document is not null && !IsEditing;
    public bool   IsNothing  => Document is null && !IsEditing;
    public bool   IsMine     => Document?.Mine == true;
    public bool   IsNotMine  => Document?.Mine == false;
    /// <summary>Mine, or in a folder whose articles are changed by whoever may add to it.</summary>
    public bool   MayEdit    => Document is { } d && (d.Mine || d.MayEdit);
    /// <summary>An admin puts what others wrote where it belongs. Their own is moved while changing it.</summary>
    public bool   MayMove    => _mayManage && Document is { Mine: false, Type: OnlineDocumentType.Article or OnlineDocumentType.Link };
    public string Title      => Document?.Title ?? "";
    public string Byline     => Document is not { } d ? "" : string.Format(CultureInfo.CurrentCulture, CommunityText.KindAndByline,
        DocumentRowVm.KindOf(d.Type), string.Format(CultureInfo.CurrentCulture, CommunityText.Byline, d.Author.Name, CommunityDates.Shown(d.UpdatedAt)))
        + (d.EditedBy is { } by ? CommonText.ListSeparator + string.Format(CultureInfo.CurrentCulture, CommunityText.LastChangedBy, by.Name) : "");
    /// <summary>Where it is, when there is more than one place it could be.</summary>
    public string ServerLine => On is { Server.IsEveConsole: false } on ? ServerChoices.Label(on.Server) : "";
    public bool   HasServerLine => ServerLine.Length > 0;
    public bool   IsLink     => Document?.Type == OnlineDocumentType.Link;
    public string LinkAddress => Document?.Url ?? "";
    public string LinkWords  => IsLink ? Document!.Body : "";
    public bool   HasLinkWords => LinkWords.Length > 0;

    private string? _pageAddress;
    /// <summary>The page shown here, or null while a link shows only where it goes.</summary>
    public string? PageAddress
    {
        get => _pageAddress;
        private set
        {
            this.RaiseAndSetIfChanged(ref _pageAddress, value);
            foreach (var name in (string[])[nameof(IsShowingPage), nameof(IsNotShowingPage), nameof(CanShowPage), nameof(ShowPageTip)]) this.RaisePropertyChanged(name);
        }
    }
    public bool   IsShowingPage    => PageAddress is not null;
    public bool   IsNotShowingPage => !IsShowingPage;
    public bool   CanShowPage      => !IsShowingPage && WebPages.IsAvailable && WebPages.AddressOf(Document?.Url) is not null;
    public string ShowPageTip      => WebPages.AddressOf(Document?.Url) is { } page ? string.Format(CultureInfo.CurrentCulture, CommunityText.TipShowPage, page.Host) : "";

    /// <summary>Shows the page a link goes to, and from now on those of its site without being asked.</summary>
    private void ShowPage()
    {
        if (!CanShowPage || WebPages.AddressOf(LinkAddress) is not { } page) return;
        WebPages.Allow(page);
        PageAddress = page.AbsoluteUri;
    }

    public string TagsLine   => string.Join(CommonText.ListSeparator, Document?.Tags ?? []);
    public bool   HasTags    => TagsLine.Length > 0;
    public string Article    => Document?.Type == OnlineDocumentType.Article ? Document.Body : "";
    public string FitText    => Document?.Type == OnlineDocumentType.Fit ? Document.Body : "";
    public bool   HasFitText => FitText.Length > 0;
    public bool   IsLayout   => Document?.Type == OnlineDocumentType.Layout;

    /// <summary>What a fit or a layout is taken with; a layout only where there are client layouts.</summary>
    public string TakeLabel => IsLayout ? CommunityText.AddLayout : CommunityText.OpenInFitting;
    public bool   CanTake   => HasFitText || (IsLayout && ClientLayoutService.IsSupported);

    private string _status = "";
    public string Status { get => _status; private set { this.RaiseAndSetIfChanged(ref _status, value); this.RaisePropertyChanged(nameof(NothingText)); } }

    /// <summary>In place of a document: how to get one, or why the one asked for did not come.</summary>
    public string NothingText => Status.Length > 0 ? Status : CommunityText.PickSomething;

    /// <summary>The server what is shown came from.</summary>
    private ServerConnection? On { get; set; }

    /// <summary>What is shown, by its id and its server. Empty when nothing is.</summary>
    public string Reference => Document is { } d && On is { } on ? OnlineServers.Reference(on.Server, d.Id) : "";

    /// <summary>Opens one. Not while something is being written, which stays.</summary>
    public async Task ReadAsync(ServerConnection from, string id)
    {
        if (IsEditing) { EditStatus = CommunityText.FinishEditing; return; }
        var mine = ++_reading;
        Status = "";
        var answer = await from.Community.DocumentAsync(id);
        if (mine != _reading || IsEditing) return;
        On = from;
        if (answer.Value is null) Status = answer.Error ?? "";
        await ShowAsync(answer.Value);
    }

    /// <summary>Shows nothing, unless something is being written.</summary>
    public void Clear()
    {
        _reading++;
        if (!IsEditing) Show(null);
    }

    private async Task ShowAsync(OnlineDocument? document)
    {
        Show(document);
        if (document is null) return;
        var mine = _reading;
        await LearnFoldersAsync(On);
        this.RaisePropertyChanged(nameof(MayMove));
        var links = await LinksAsync(document.Subjects);
        if (mine != _reading || document != Document) return;
        foreach (var link in links) Subjects.Add(link);
    }

    private void Show(OnlineDocument? document)
    {
        Subjects.Clear();
        Document = document;
        Reactions = document is null ? null : new ReactionsViewModel(document.Id, document.Reactions, () => On?.Community, said => Status = said);
        PageAddress = WebPages.IsAvailable && WebPages.AddressOf(document?.Url) is { } page && WebPages.IsAllowed(page) ? page.AbsoluteUri : null;
        RaiseReader();
    }

    private ReactionsViewModel? _reactions;
    /// <summary>The reactions to what is shown.</summary>
    public ReactionsViewModel? Reactions { get => _reactions; private set => this.RaiseAndSetIfChanged(ref _reactions, value); }

    private void RaiseReader()
    {
        foreach (var name in (string[])[nameof(IsReading), nameof(IsNothing), nameof(IsMine), nameof(IsNotMine), nameof(MayEdit), nameof(MayMove), nameof(Title), nameof(Byline),
                     nameof(ServerLine), nameof(HasServerLine), nameof(IsLink), nameof(LinkAddress), nameof(LinkWords), nameof(HasLinkWords), nameof(TagsLine),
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
        if (Document is not { Mine: true } d || On is not { } on || Confirm is null) return;
        if (!await Confirm(string.Format(CultureInfo.CurrentCulture, CommunityText.ConfirmDeleteDocument, d.Title))) return;
        var answer = await on.Community.RemoveDocumentAsync(d);
        if (!answer.Ok) { Status = answer.Error ?? ""; return; }
        if (Document?.Id == d.Id) Show(null);
    }

    private async Task ReportAsync()
    {
        if (Document is not { Mine: false } d || On is not { } on || AskReport is null || await AskReport(d.Author.Name) is not { } report) return;
        var answer = await on.Community.ReportAsync(d.Id, report.Reason, report.Note);
        Status = answer.Ok ? CommunityText.ReportSent : answer.Error ?? "";
    }

    /// <summary>An admin puts somebody else's in another folder, or in none.</summary>
    private async Task MoveAsync()
    {
        if (Document is not { } d || On is not { } on || AskFolder is null) return;
        if (await AskFolder(FolderChoices(d.FolderId, all: true), d.FolderId) is not { } to || to.Id == d.FolderId) return;
        var answer = await on.Community.MoveAsync(d, to.Id);
        if (answer.Value is { } moved) await ShowAsync(moved);
        else Status = answer.Error ?? "";
    }

    // ── Folders ──────────────────────────────────────────────────────────────

    private IReadOnlyList<OnlineFolder> _known = [];
    private bool _mayManage;
    private int _asked;

    private async Task LearnFoldersAsync(ServerConnection? on)
    {
        var mine = ++_asked;
        var list = on is null ? null : (await on.Community.FoldersAsync()).Value;
        if (mine != _asked) return;
        _known     = list?.Folders ?? [];
        _mayManage = list?.MayManage == true;
    }

    /// <summary>The folders by their whole path: those the user may add to and the one it is in, or all of them.</summary>
    private List<FolderChoice> FolderChoices(string? now, bool all)
    {
        var paths = FolderPaths.Of(_known);
        List<FolderChoice> choices = [.. paths.Where(p => all || p.Folder.MayAdd || p.Folder.Id == now).Select(p => new FolderChoice(p.Folder.Id, p.Path))];
        return all ? [new FolderChoice(null, CommunityText.NoFolder), .. choices] : choices;
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    private string _editType = OnlineDocumentType.Article;
    private OnlineDocument? _editing;   // The one being changed, or null for a new one.
    private (string Title, string Tags, string Body, string Url, string? Folder) _before;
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
    public bool   IsEditingLink    => _editType == OnlineDocumentType.Link;
    public bool   IsSharingFit     => _editType == OnlineDocumentType.Fit;
    public string EditHeading      => _editing is not null ? CommunityText.HeadingChange : _editType switch
    {
        OnlineDocumentType.Fit    => CommunityText.HeadingShareFit,
        OnlineDocumentType.Layout => CommunityText.HeadingShareLayout,
        OnlineDocumentType.Link   => CommunityText.HeadingLink,
        _                         => CommunityText.HeadingWrite,
    };
    public string EditNote => ServerChoices.ReadersOf(EditServer?.Value.Server) + _editType switch
    {
        OnlineDocumentType.Layout => " " + CommunityText.LayoutNote,
        OnlineDocumentType.Link   => " " + CommunityText.LinkNote,
        _                         => "",
    };
    public string PublishLabel => _editing is null ? CommunityText.Publish : CommunityText.SaveChanges;

    private string _editTitle = "";
    public string EditTitle { get => _editTitle; set { this.RaiseAndSetIfChanged(ref _editTitle, value ?? ""); this.RaisePropertyChanged(nameof(CanPublish)); } }

    private string _editTags = "";
    public string EditTags { get => _editTags; set => this.RaiseAndSetIfChanged(ref _editTags, value ?? ""); }

    private string _editBody = "";
    public string EditBody { get => _editBody; set { this.RaiseAndSetIfChanged(ref _editBody, value ?? ""); this.RaisePropertyChanged(nameof(CanPublish)); } }

    private string _editUrl = "";
    /// <summary>The address of the page a link goes to.</summary>
    public string EditUrl { get => _editUrl; set { this.RaiseAndSetIfChanged(ref _editUrl, value ?? ""); this.RaisePropertyChanged(nameof(CanPublish)); } }

    // Which server a new one goes to. One that is there already stays where it is.
    public ObservableCollection<Choice<ServerConnection>> EditServers { get; } = [];
    public bool HasServerChoice => _editing is null && EditServers.Count > 1;

    private Choice<ServerConnection>? _editServer;
    public Choice<ServerConnection>? EditServer
    {
        get => _editServer;
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null || value == _editServer) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _editServer, value);
            this.RaisePropertyChanged(nameof(EditNote));
            _ = OfferFoldersAsync(null);
        }
    }

    /// <summary>An article or a link can be put in a folder, where it is browsed. A fit or a layout is found by what it is for.</summary>
    public bool CanBrowse => (IsEditingArticle || IsEditingLink) && _editing is null or { Mine: true };
    public ObservableCollection<FolderChoice> EditFolders { get; } = [];
    public bool HasFolders   => EditFolders.Count > 0;
    public bool HasNoFolders => CanBrowse && !HasFolders;

    private bool _isBrowsable;
    public bool IsBrowsable { get => _isBrowsable; set { this.RaiseAndSetIfChanged(ref _isBrowsable, value); this.RaisePropertyChanged(nameof(IsPickingFolder)); } }
    public bool IsPickingFolder => IsBrowsable && HasFolders;

    private FolderChoice? _editFolder;
    public FolderChoice? EditFolder
    {
        get => _editFolder;
        set
        {
            if (value is null || value == _editFolder) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _editFolder, value);
        }
    }

    private string? ChosenFolder => CanBrowse && IsPickingFolder ? EditFolder?.Id : null;

    /// <summary>Offers the folders of the server it goes to, with one of them chosen: the one asked for, or the first.</summary>
    private async Task OfferFoldersAsync(string? folder)
    {
        await LearnFoldersAsync(EditServer?.Value);
        if (!IsEditing) return;
        EditFolders.Clear();
        foreach (var f in FolderChoices(folder, all: false)) EditFolders.Add(f);
        _editFolder = EditFolders.FirstOrDefault(f => f.Id == folder) ?? EditFolders.FirstOrDefault();
        if (folder is not null && _editFolder?.Id != folder) IsBrowsable = false;
        foreach (var name in (string[])[nameof(EditFolder), nameof(HasFolders), nameof(HasNoFolders), nameof(IsPickingFolder)]) this.RaisePropertyChanged(name);
    }

    private bool _isPreview;
    /// <summary>The article as it will be read, in place of the box it is written in.</summary>
    public bool IsPreview { get => _isPreview; set { this.RaiseAndSetIfChanged(ref _isPreview, value); RaiseWriting(); } }

    private bool _isMarkdown, _onlyMarkdown;
    /// <summary>Whether the article is written as Markdown, in place of how it will look. Kept for the next one.</summary>
    public bool IsMarkdown
    {
        get => _isMarkdown;
        set
        {
            if (value == _isMarkdown) return;
            // ⚠️ What the other box has no place for would be gone at the first word changed there.
            _onlyMarkdown = !value && !ChatRich.Keeps(EditBody);
            this.RaiseAndSetIfChanged(ref _isMarkdown, value);
            if (_onlyMarkdown)
            {
                // ⚠️ Ticked again only once it has finished being cleared, or its box does not hear of it.
                OnUi.Post(() => { this.RaiseAndSetIfChanged(ref _isMarkdown, true, nameof(IsMarkdown)); RaiseWriting(); });
                return;
            }
            UiState.SetBool(UiState.ArticlesAsMarkdown, value);
            RaiseWriting();
        }
    }

    /// <summary>It stays Markdown, as something in it can only be written so.</summary>
    public bool ShowsOnlyMarkdown  => IsEditingArticle && _onlyMarkdown;
    public bool IsWritingMarkdown  => !IsPreview && IsMarkdown;
    public bool IsWritingFormatted => !IsPreview && !IsMarkdown;

    private void RaiseWriting()
    {
        foreach (var name in (string[])[nameof(ShowsOnlyMarkdown), nameof(IsWritingMarkdown), nameof(IsWritingFormatted)]) this.RaisePropertyChanged(name);
    }

    private string _editStatus = "";
    public string EditStatus { get => _editStatus; private set => this.RaiseAndSetIfChanged(ref _editStatus, value); }

    private bool _publishing;
    public bool CanPublish => IsEditing && !_publishing && EditTitle.Trim().Length > 0 && (IsEditingLink ? EditUrl : EditBody).Trim().Length > 0;

    private bool IsChanged => _before != (EditTitle, EditTags, EditBody, EditUrl, ChosenFolder) || !_subjectsBefore.SequenceEqual(_editSubjects);

    /// <summary>Something to share, for the user to look over and publish: nothing is sent until they do.</summary>
    /// <param name="to">The server it was begun for, or null for the first signed in to.</param>
    public async Task ShareAsync(NewDocument draft, ServerConnection? to = null)
    {
        if (!await MayLeaveAsync()) return;
        var servers = await _servers.SignedInAsync();
        await StartEditAsync(null, draft, servers, servers.FirstOrDefault(s => s == to) ?? (servers.Count > 0 ? servers[0] : null));
    }

    private async Task EditAsync()
    {
        if (!MayEdit || Document is not { } d || On is not { } on) return;
        await StartEditAsync(d, new NewDocument(d.Type, d.Title, d.Body, d.Tags, d.Subjects, d.Url, d.FolderId), [on], on);
    }

    private async Task StartEditAsync(OnlineDocument? was, NewDocument draft, IReadOnlyList<ServerConnection> servers, ServerConnection? on)
    {
        var (type, title, body, tags, subjects, url, folder) = draft;
        _editing   = was;
        _editType  = type;
        EditUrl    = url ?? "";
        ServerChoices.Fill(EditServers, servers);
        _editServer = EditServers.FirstOrDefault(s => s.Value == on);
        EditFolders.Clear();
        IsBrowsable = folder is not null;
        EditTitle  = title;
        EditTags   = string.Join(CommonText.ListSeparator, tags);
        EditBody   = body;
        EditStatus = "";
        IsPreview  = false;
        _onlyMarkdown = IsEditingArticle && !ChatRich.Keeps(body);
        _isMarkdown   = _onlyMarkdown || UiState.GetBool(UiState.ArticlesAsMarkdown, defaultValue: false);
        this.RaisePropertyChanged(nameof(IsMarkdown));
        RaiseWriting();
        foreach (var name in (string[])[nameof(IsEditingArticle), nameof(IsEditingLink), nameof(HasServerChoice), nameof(EditServer), nameof(CanBrowse), nameof(IsSharingFit), nameof(EditHeading), nameof(EditNote), nameof(PublishLabel)])
            this.RaisePropertyChanged(name);
        LinkPicked = null;
        LinkText   = "";
        EditSubjects.Clear();
        _subjectsBefore = subjects;
        IsEditing = true;
        if (CanBrowse) await OfferFoldersAsync(folder);
        _before = (EditTitle, EditTags, EditBody, EditUrl, ChosenFolder);
        await SetLinksAsync(subjects);
    }

    private async Task PublishAsync()
    {
        if (EditServer?.Value is not { } to) { EditStatus = SettingsText.OnlineErrNotSignedIn; return; }
        SetPublishing(true);
        try
        {
            var tags     = EditTags.Split([',', '、', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var subjects = _editSubjects;
            var url      = IsEditingLink ? EditUrl.Trim() : null;
            var answer = _editing is { } was
                ? await to.Community.EditDocumentAsync(was, new DocumentEdit(EditTitle.Trim(), EditBody, tags, subjects, was.Version, url))
                : await to.Community.ShareAsync(new NewDocument(_editType, EditTitle.Trim(), EditBody, tags, subjects, url, ChosenFolder));

            if (answer.Value is not { } saved) { EditStatus = answer.Error ?? ""; return; }
            if (CanBrowse && saved.FolderId != ChosenFolder)
            {
                // The words are saved whatever comes of this, so what is changed from here on is that version.
                var moved = await to.Community.MoveAsync(saved, ChosenFolder);
                if (moved.Value is null) { _editing = saved; EditStatus = moved.Error ?? ""; return; }
                saved = moved.Value;
            }
            On = to;
            IsEditing = false;
            _reading++;
            // Not waited for: the site may be slow, and the link is there without it.
            if (saved is { Type: OnlineDocumentType.Link, Icon: null }) _ = LinkIcons.GiveAsync(to, saved.Id, saved.Url);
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
