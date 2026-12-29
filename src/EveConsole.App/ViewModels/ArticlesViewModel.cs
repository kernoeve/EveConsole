using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A line of the tree: a server, a folder on it, or an article or link in a folder.</summary>
public sealed class ArticleNodeVm : ReactiveObject
{
    public ArticleNodeVm(ServerConnection on, bool mayManage) =>
        (On, MayAdd, Key, Name, IsServer, Tip) = (on, mayManage, on.Server.Address, on.Server.Name, true, on.Server.Host);

    public ArticleNodeVm(ServerConnection on, OnlineFolder folder)
    {
        (On, Folder, MayAdd, Key, Name) = (on, folder, folder.MayAdd, OnlineServers.Reference(on.Server, folder.Id), folder.Name);
        Tip = folder.Add switch
        {
            FolderAdd.Everyone => CommunityText.FolderForEveryone,
            FolderAdd.Groups   => string.Format(CultureInfo.CurrentCulture, CommunityText.FolderForGroups, string.Join(CommonText.ListSeparator, folder.Groups.Select(GroupVm.NameOf))),
            _                  => CommunityText.FolderForAdmins,
        };
    }

    public ArticleNodeVm(ServerConnection on, ListedDocument document) =>
        (On, Document, Key, Name, Tip) = (on, document, OnlineServers.Reference(on.Server, document.Id), document.Title, new DocumentRowVm(on, document).Byline);

    public ServerConnection On { get; }
    public OnlineFolder?   Folder   { get; }
    public ListedDocument? Document { get; }
    public bool IsServer   { get; }
    public bool IsFolder   => Folder is not null;
    public bool IsPlace    => Document is null;
    public bool IsArticle  => Document?.Type == OnlineDocumentType.Article;
    public bool IsLink     => Document?.Type == OnlineDocumentType.Link;
    /// <summary>The icon of the site a link goes to, when it has one.</summary>
    public Bitmap? Icon    => LinkIcons.Picture(Document?.Icon);
    public bool HasIcon    => Icon is not null;
    public bool IsPlainLink => IsLink && !HasIcon;
    /// <summary>Its id with its server: two servers may use the same one.</summary>
    public string Key  { get; }
    public string Name { get; }
    public string Tip  { get; }

    /// <summary>Whether the user may put something here.</summary>
    public bool MayAdd { get; }
    /// <summary>A folder that is not for the user to add to carries a lock.</summary>
    public bool IsClosed => IsFolder && !MayAdd;

    public ObservableCollection<ArticleNodeVm> Children { get; } = [];

    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => this.RaiseAndSetIfChanged(ref _isExpanded, value); }
}

/// <summary>
/// The Articles tool: the articles of every server signed in to, and the pages elsewhere that are
/// listed among them, in the folders each server's admins made, beside the one that is read or written.
/// </summary>
public sealed class ArticlesViewModel : ReactiveObject
{
    private readonly OnlineServers _servers;
    private readonly HashSet<string> _open = [];     // Which lines are open, kept when the tree is read again.
    private readonly HashSet<string> _seen = [];     // Servers already shown once: a new one starts open.
    private List<(ServerConnection On, FolderList Folders, IReadOnlyList<ListedDocument> Documents)> _read = [];

    private bool _onScreen;
    private int _asked;   // Goes up with each load: an answer to an earlier one is dropped.

    public ArticlesViewModel(OnlineServers servers, SubjectNames names, GroupDirectory directory)
    {
        _servers = servers;
        Pane     = new DocumentPaneViewModel(servers, names);

        var manages = this.WhenAnyValue(x => x.MayManage);
        var folder  = this.WhenAnyValue(x => x.MayManage, x => x.Selected, (may, node) => may && node?.IsFolder == true);
        RefreshCommand      = ReactiveCommand.CreateFromTask(LoadAsync);
        SetUpCommand        = ReactiveCommand.Create(EntityNavigator.Instance.OnlineSettings);
        WriteCommand        = ReactiveCommand.CreateFromTask(() => WriteAsync(OnlineDocumentType.Article));
        AddLinkCommand      = ReactiveCommand.CreateFromTask(() => WriteAsync(OnlineDocumentType.Link));
        NewFolderCommand    = ReactiveCommand.CreateFromTask(() => EditFolderAsync(null), manages);
        EditFolderCommand   = ReactiveCommand.CreateFromTask(() => EditFolderAsync(Selected?.Folder), folder);
        DeleteFolderCommand = ReactiveCommand.CreateFromTask(DeleteFolderAsync, folder);
        GroupsCommand       = ReactiveCommand.CreateFromTask(async () => { if (SelectedServer is { } on && AskGroups is not null) { await AskGroups(new GroupsViewModel(on, directory)); await LoadAsync(); } }, manages);

        this.WhenAnyValue(x => x.Search).Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(200), RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => Build());
        Pane.WhenAnyValue(x => x.Document).Subscribe(_ => Follow());
    }

    public ReactiveCommand<Unit, Unit> RefreshCommand      { get; }
    public ReactiveCommand<Unit, Unit> SetUpCommand        { get; }
    public ReactiveCommand<Unit, Unit> WriteCommand        { get; }
    public ReactiveCommand<Unit, Unit> AddLinkCommand      { get; }
    public ReactiveCommand<Unit, Unit> NewFolderCommand    { get; }
    public ReactiveCommand<Unit, Unit> EditFolderCommand   { get; }
    public ReactiveCommand<Unit, Unit> DeleteFolderCommand { get; }
    public ReactiveCommand<Unit, Unit> GroupsCommand       { get; }

    /// <summary>Asks a yes or no. Set by the view, as are the next two.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }
    /// <summary>Asks how a folder is to be: null when nothing was changed.</summary>
    public Func<FolderEditViewModel, Task<FolderSet?>>? AskFolder { get; set; }
    /// <summary>Shows a server's groups, to be changed there.</summary>
    public Func<GroupsViewModel, Task>? AskGroups { get; set; }

    /// <summary>The one that is read or written.</summary>
    public DocumentPaneViewModel Pane { get; }

    private IReadOnlyList<ArticleNodeVm> _roots = [];
    public IReadOnlyList<ArticleNodeVm> Roots { get => _roots; private set => this.RaiseAndSetIfChanged(ref _roots, value); }

    private bool _building;
    private ArticleNodeVm? _selected;
    public ArticleNodeVm? Selected
    {
        get => _selected;
        set
        {
            // While the tree is replaced its control lets go of the line it had; that is nobody's choice.
            if (_building || ReferenceEquals(value, _selected)) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(MayManage));
            if (value?.Document is { } d && value.Key != Pane.Reference) _ = Pane.ReadAsync(value.On, d.Id);
        }
    }

    private ServerConnection? SelectedServer => Selected?.On ?? (_read.Count == 1 ? _read[0].On : null);

    /// <summary>Whether the user runs the server of what is selected.</summary>
    public bool MayManage => SelectedServer is { } on && _read.Exists(r => r.On == on && r.Folders.MayManage);

    private string _search = "";
    public string Search { get => _search; set => this.RaiseAndSetIfChanged(ref _search, value ?? ""); }

    private bool _isSignedOut;
    public bool IsSignedOut { get => _isSignedOut; private set { this.RaiseAndSetIfChanged(ref _isSignedOut, value); this.RaisePropertyChanged(nameof(IsSignedIn)); } }
    public bool IsSignedIn => !IsSignedOut;

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    public void Opened()
    {
        if (_onScreen) return;
        _onScreen = true;
        _servers.ContentChanged += OnChanged;
        _servers.Changed        += OnServersChanged;
        _ = LoadAsync();
    }

    public void Closed()
    {
        if (!_onScreen) return;
        _onScreen = false;
        _servers.ContentChanged -= OnChanged;
        _servers.Changed        -= OnServersChanged;
    }

    private void OnServersChanged() => OnUi.Post(() => _ = LoadAsync());
    private void OnChanged(ServerConnection on, IReadOnlyList<OnlineSubject> subjects) => OnUi.Post(() => _ = LoadAsync());

    // ── The tree ─────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        var mine  = ++_asked;
        var there = await _servers.SignedInAsync();
        if (mine != _asked) return;
        IsSignedOut = there.Count == 0;
        if (_read.Count == 0) Status = IsSignedOut ? "" : CommonText.Loading;

        var read = await Task.WhenAll(there.Select(async on =>
        {
            var (folders, documents) = (on.Community.FoldersAsync(), on.Community.BrowsableAsync());
            return (On: on, Folders: await folders, Documents: await documents);
        }));
        if (mine != _asked) return;

        // One that gave no answer keeps its line, with why: the others are no worse for it.
        _read  = [.. read.Select(r => (r.On, r.Folders.Value ?? new FolderList([], false), r.Documents.Value ?? []))];
        var trouble = read.Select(r => (r.On, Error: r.Folders.Error ?? r.Documents.Error)).Where(r => r.Error is not null).Select(r => $"{r.On.Server.Name}: {r.Error}").ToList();
        Build();
        Status = trouble.Count > 0 ? string.Join('\n', trouble)
               : !IsSignedOut && _read.TrueForAll(r => r.Documents.Count == 0) ? CommunityText.NoArticles : "";
        if (IsSignedOut) Pane.Clear();

        // The user's own from before links had one, or added where the site did not answer.
        foreach (var (on, _, documents) in _read)
            foreach (var d in documents.Where(d => d is { Mine: true, Type: OnlineDocumentType.Link, Icon: null })) _ = LinkIcons.GiveAsync(on, d.Id, d.Url);
    }

    /// <summary>Lists what was read, narrowed to what is searched for.</summary>
    private void Build()
    {
        Note(Roots);
        var words  = Search.Trim();
        var chosen = Selected?.Key;
        List<ArticleNodeVm> roots = [];
        foreach (var (on, folders, documents) in _read)
        {
            var root = new ArticleNodeVm(on, folders.MayManage);
            var inFolder = documents.Where(d => words.Length == 0 || d.Title.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                                                || d.Tags.Any(t => t.Contains(words, StringComparison.CurrentCultureIgnoreCase)))
                .ToLookup(d => d.FolderId ?? "");
            Fill(root, folders.Folders.ToLookup(f => f.ParentId ?? ""), inFolder, "", searching: words.Length > 0);
            if (_seen.Add(root.Key)) _open.Add(root.Key);
            root.IsExpanded = words.Length > 0 || _open.Contains(root.Key);
            roots.Add(root);
        }

        _building = true;
        try { Roots = roots; }
        finally { _building = false; }

        // The article on the right stays the one chosen; without one, the line that was.
        _selected = null;
        if (!Follow()) Selected = Every(Roots).FirstOrDefault(n => n.Key == chosen);
        this.RaisePropertyChanged(nameof(MayManage));
    }

    /// <summary>Chooses the line of what is shown on the right, with the folders it is in open. False when it has none.</summary>
    private bool Follow()
    {
        if (Pane.Document is not { FolderId: not null } || PathTo(Roots, Pane.Reference) is not { } path) return false;
        foreach (var above in path[..^1]) above.IsExpanded = true;
        Selected = path[^1];
        return true;
    }

    private static List<ArticleNodeVm>? PathTo(IEnumerable<ArticleNodeVm> nodes, string key)
    {
        foreach (var n in nodes)
        {
            if (n.Key == key) return [n];
            if (PathTo(n.Children, key) is { } below) return [n, .. below];
        }
        return null;
    }

    private void Fill(ArticleNodeVm into, ILookup<string, OnlineFolder> folders, ILookup<string, ListedDocument> documents, string parent, bool searching)
    {
        foreach (var f in FolderPaths.Sorted(folders[parent]))
        {
            var node = new ArticleNodeVm(into.On, f);
            Fill(node, folders, documents, f.Id, searching);
            if (searching && node.Children.Count == 0) continue;
            node.IsExpanded = searching || _open.Contains(node.Key);
            into.Children.Add(node);
        }
        if (parent.Length == 0) return;
        foreach (var d in documents[parent].OrderBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase)) into.Children.Add(new ArticleNodeVm(into.On, d));
    }

    /// <summary>Keeps which lines are open. Not while searching, which opens them all.</summary>
    private void Note(IEnumerable<ArticleNodeVm> nodes)
    {
        if (!_searched)
        {
            foreach (var n in Every(nodes).Where(n => n.IsPlace))
            {
                if (n.IsExpanded) _open.Add(n.Key);
                else _open.Remove(n.Key);
            }
        }
        _searched = Search.Trim().Length > 0;
    }

    private bool _searched;   // Whether the tree on screen is one narrowed by a search.

    private static IEnumerable<ArticleNodeVm> Every(IEnumerable<ArticleNodeVm> nodes) => nodes.SelectMany(n => Every(n.Children).Prepend(n));

    // ── Doing something ──────────────────────────────────────────────────────

    /// <summary>Begins one for the folder selected, or the folder of the article that is, when the user may add there.</summary>
    private Task WriteAsync(string type)
    {
        var id = Selected?.Folder?.Id ?? Selected?.Document?.FolderId;
        var folder = _read.Where(r => r.On == SelectedServer).SelectMany(r => r.Folders.Folders).FirstOrDefault(f => f.Id == id && f.MayAdd);
        return Pane.ShareAsync(new NewDocument(type, "", "", [], [], FolderId: folder?.Id), SelectedServer);
    }

    private async Task EditFolderAsync(OnlineFolder? folder)
    {
        if (SelectedServer is not { } on || AskFolder is null || _read.Find(r => r.On == on) is not { Folders: { } list }) return;
        var groups = await on.Community.GroupsAsync();
        if (groups.Value is not { } known) { Status = groups.Error ?? ""; return; }
        if (await AskFolder(new FolderEditViewModel(folder, folder is null ? Selected?.Folder?.Id : folder.ParentId, list.Folders, known.Groups)) is not { } set) return;

        var saved = await on.Community.SaveFolderAsync(folder?.Id, set);
        if (saved.Value is { } made) { if (made.ParentId is { } above) _open.Add(OnlineServers.Reference(on.Server, above)); }
        else Status = saved.Error ?? "";
    }

    private async Task DeleteFolderAsync()
    {
        if (Selected is not { Folder: { } folder, On: var on } || Confirm is null) return;
        if (!await Confirm(string.Format(CultureInfo.CurrentCulture, CommunityText.ConfirmDeleteFolder, folder.Name))) return;
        var gone = await on.Community.RemoveFolderAsync(folder.Id);
        if (!gone.Ok) Status = gone.Error ?? "";
    }
}
