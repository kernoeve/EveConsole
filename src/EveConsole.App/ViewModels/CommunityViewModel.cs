using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The Community tool: the articles, fits and layouts everybody has shared on a server, beside the one
/// that is read or written.
/// </summary>
public sealed class CommunityViewModel : ReactiveObject
{
    private readonly OnlineServers _servers;

    private bool _open;
    private int _listed;    // Goes up with each load of the list: an answer to an earlier one is dropped.
    private string? _next;

    public CommunityViewModel(OnlineServers servers, SubjectNames names)
    {
        _servers = servers;
        _kind    = Kinds[0];
        Pane     = new DocumentPaneViewModel(servers, names);

        RefreshCommand  = ReactiveCommand.CreateFromTask(LoadAsync);
        LoadMoreCommand = ReactiveCommand.CreateFromTask(LoadMoreAsync);
        SetUpCommand    = ReactiveCommand.Create(EntityNavigator.Instance.OnlineSettings);
        WriteCommand    = ReactiveCommand.CreateFromTask(() => Pane.ShareAsync(new NewDocument(OnlineDocumentType.Article, "", "", [], []), Server?.Value));
        AddLinkCommand  = ReactiveCommand.CreateFromTask(() => Pane.ShareAsync(new NewDocument(OnlineDocumentType.Link, "", "", [], []), Server?.Value));

        // ⚠️ Throttled: a search asks the service, which counts what each character asks.
        this.WhenAnyValue(x => x.Search).Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(500), RxSchedulers.MainThreadScheduler)
            .Subscribe(text => { if (_open) _ = LoadAsync(); });
    }

    public ReactiveCommand<Unit, Unit> RefreshCommand  { get; }
    public ReactiveCommand<Unit, Unit> LoadMoreCommand { get; }
    public ReactiveCommand<Unit, Unit> SetUpCommand    { get; }
    public ReactiveCommand<Unit, Unit> WriteCommand    { get; }
    public ReactiveCommand<Unit, Unit> AddLinkCommand  { get; }

    /// <summary>The one that is read or written.</summary>
    public DocumentPaneViewModel Pane { get; }

    // ── Which server ─────────────────────────────────────────────────────────

    public ObservableCollection<Choice<ServerConnection>> Servers { get; } = [];
    public bool HasServers => Servers.Count > 1;

    private Choice<ServerConnection>? _server;
    public Choice<ServerConnection>? Server
    {
        get => _server;
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null || value == _server) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _server, value);
            Documents.Clear();
            if (_open) _ = LoadAsync();
        }
    }

    // ── The list ─────────────────────────────────────────────────────────────

    public static IReadOnlyList<Choice<string>> Kinds { get; } =
    [
        new("",                         CommunityText.FilterAll),
        new(OnlineDocumentType.Article, CommunityText.FilterArticles),
        new(OnlineDocumentType.Link,    CommunityText.FilterLinks),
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
            if (value is not null && value.Document.Id != Pane.Document?.Id) _ = Pane.ReadAsync(value.On, value.Document.Id);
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

    private void OnServersChanged() => OnUi.Post(() => _ = LoadAsync());
    private void OnChanged(ServerConnection on, IReadOnlyList<OnlineSubject> subjects) => OnUi.Post(() => { if (on == Server?.Value) _ = LoadAsync(); });

    /// <summary>Opens one, from a link elsewhere.</summary>
    public async Task OpenAsync(string reference)
    {
        if (await _servers.FindAsync(reference) is not var (on, id)) { Status = CommunityText.ErrNotThere; return; }
        await ListServersAsync();
        if (Servers.FirstOrDefault(s => s.Value == on) is { } server) Server = server;
        Selected = Documents.FirstOrDefault(d => d.Document.Id == id);
        if (Selected is null) await Pane.ReadAsync(on, id);
    }

    /// <summary>Those signed in to, the one chosen kept while it is among them.</summary>
    private async Task ListServersAsync()
    {
        var there = await _servers.SignedInAsync();
        if (!ServerChoices.Fill(Servers, there)) return;
        _server = Servers.FirstOrDefault(s => s.Value.Server.Address == _server?.Value.Server.Address) ?? Servers.FirstOrDefault();
        this.RaisePropertyChanged(nameof(Server));
        this.RaisePropertyChanged(nameof(HasServers));
    }

    private DocumentQuery Query(string? cursor = null) =>
        new(Type: Kind.Value.Length == 0 ? null : Kind.Value, Mine: MineOnly, Text: Search.Trim(), Cursor: cursor);

    private async Task LoadAsync()
    {
        var mine = ++_listed;
        await ListServersAsync();
        if (mine != _listed) return;
        IsSignedOut = Server is null;
        if (Server?.Value is not { } on)
        {
            Documents.Clear();
            SetNext(null);
            Pane.Clear();
            Status = "";
            return;
        }

        if (Documents.Count == 0) Status = CommonText.Loading;
        var answer = await on.Community.DocumentsAsync(Query());
        if (mine != _listed) return;
        if (answer.Code == OnlineServices.NotSignedIn) return;   // Signed out just now, which loads this again.

        Documents.Clear();
        foreach (var d in answer.Value?.Documents ?? []) Documents.Add(new DocumentRowVm(on, d));
        SetNext(answer.Value?.NextCursor);
        Status = answer.Error ?? (Documents.Count == 0 ? CommunityText.NoDocuments : "");
        Selected = Documents.FirstOrDefault(d => d.Document.Id == Pane.Document?.Id);
    }

    private void SetNext(string? cursor)
    {
        _next = cursor;
        HasMore = cursor is not null;
    }

    private async Task LoadMoreAsync()
    {
        if (_next is not { } cursor || Server?.Value is not { } on) return;
        var mine = _listed;
        var answer = await on.Community.DocumentsAsync(Query(cursor));
        if (mine != _listed) return;
        if (answer.Value is not { } page) { Status = answer.Error ?? ""; return; }
        foreach (var d in page.Documents) Documents.Add(new DocumentRowVm(on, d));
        SetNext(page.NextCursor);
    }
}
