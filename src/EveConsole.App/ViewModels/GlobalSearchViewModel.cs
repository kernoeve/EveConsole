using System.Collections.ObjectModel;
using System.Reactive;
using System.Text.Json;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A line of the search box's results.</summary>
public sealed class FoundRow(Found found, string? heading) : ReactiveObject
{
    public Found   Found   { get; } = found;
    public string  Name    => Found.Name;
    public string  Detail  => Found.Detail;

    /// <summary>Its kind, on the first of a kind.</summary>
    public string? Heading { get; } = heading;

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => this.RaiseAndSetIfChanged(ref _isSelected, value); }

    private Bitmap? _picture;
    private bool    _asked;
    /// <summary>The item's, pilot's, corporation's or alliance's picture, fetched when it is first shown.</summary>
    public Bitmap? Picture
    {
        get
        {
            if (!_asked) { _asked = true; _ = LoadPictureAsync(); }
            return _picture;
        }
    }

    /// <summary>What stands in the picture's place for what has none.</summary>
    public string Symbol => Found.Kind switch
    {
        FoundKind.Tool or FoundKind.SettingsPage               => Found.Kind == FoundKind.Tool ? "▤" : "⚙",
        FoundKind.SolarSystem                                  => "✦",
        FoundKind.Constellation or FoundKind.Region            => "✧",
        FoundKind.Station or FoundKind.Structure               => "⌂",
        FoundKind.Contract or FoundKind.PublicContract         => "≡",
        FoundKind.Plan                                         => "⚒",
        _                                                      => "",
    };

    private async Task LoadPictureAsync()
    {
        var picture = Found.Kind switch
        {
            FoundKind.Item => await ItemIcons.GetAsync((int)Found.Id),
            FoundKind.MyCharacter or FoundKind.Pilot         => await EveImageCache.GetAsync($"https://images.evetech.net/characters/{Found.Id}/portrait?size=32"),
            FoundKind.MyCorporation or FoundKind.Corporation => await EveImageCache.GetAsync($"https://images.evetech.net/corporations/{Found.Id}/logo?size=32"),
            FoundKind.Alliance                               => await EveImageCache.GetAsync($"https://images.evetech.net/alliances/{Found.Id}/logo?size=32"),
            _ => null,
        };
        if (picture is null) return;
        OnUi.Post(() => { _picture = picture; this.RaisePropertyChanged(nameof(Picture)); });
    }
}

/// <summary>
/// The search box: anything in the app by part of its name, opened with Enter.
///
/// <para>⚠️ Results come in three steps, each shown as it is there. The first two may sort the list again, being over before anyone can
/// have read it; what EVE answers later only ever goes underneath, so the line somebody is about to open never moves.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "The search in hand disposes its own token source.")]
public sealed class GlobalSearchViewModel : ReactiveObject
{
    private const int MaxRecent = 12;

    /// <summary>How long typing has to rest before the first search, and before EVE is asked.</summary>
    internal static TimeSpan Rest { get; set; } = TimeSpan.FromMilliseconds(60);
    internal static TimeSpan RestEve { get; set; } = TimeSpan.FromMilliseconds(450);

    private readonly GlobalSearch _search;
    private readonly AppErrorLogger _errors;
    private readonly IReadOnlyList<Found> _pages;
    private readonly Action<Found> _open;

    private CancellationTokenSource? _typing;
    private string _shownFor = "";
    private bool   _moved, _openWhenShown;

    public ObservableCollection<FoundRow> Rows { get; } = [];

    /// <summary>Something was opened: the box goes away.</summary>
    public event Action? Opened;

    public ReactiveCommand<Unit, Unit> ClearRecentCommand { get; }

    /// <param name="pages">The app's tools and settings pages.</param>
    /// <param name="open">Opens one thing found.</param>
    public GlobalSearchViewModel(GlobalSearch search, AppErrorLogger errors, IReadOnlyList<Found> pages, Action<Found> open)
    {
        (_search, _errors, _pages, _open) = (search, errors, pages, open);
        ClearRecentCommand = ReactiveCommand.Create(ClearRecent);
    }

    private string _text = "";
    public string Text
    {
        get => _text;
        set
        {
            if (value == _text) return;
            this.RaiseAndSetIfChanged(ref _text, value ?? "");
            _ = SearchAsync(_text.Trim());
        }
    }

    private string _note = "";
    /// <summary>What the list is short of, and why.</summary>
    public string Note { get => _note; private set => this.RaiseAndSetIfChanged(ref _note, value); }

    private bool _showsRecent;
    public bool ShowsRecent { get => _showsRecent; private set => this.RaiseAndSetIfChanged(ref _showsRecent, value); }

    public FoundRow? Selected => Rows.FirstOrDefault(r => r.IsSelected);

    /// <summary>The box comes up: empty, with what was opened last.</summary>
    public void Start()
    {
        _text = "";
        this.RaisePropertyChanged(nameof(Text));
        _ = SearchAsync("");
        _ = PrepareAsync();
    }

    private async Task PrepareAsync()
    {
        try { await Task.Run(() => _search.PrepareAsync()); }
        catch (Exception ex) { _errors.Log(nameof(GlobalSearchViewModel), "reading the game data's names", ex); }
    }

    /// <summary>The box is gone: what is still being looked for isn't needed.</summary>
    public void Stop() => _typing?.Cancel();

    // ── Searching ────────────────────────────────────────────────────────────

    private async Task SearchAsync(string text)
    {
        if (_typing is { } before) await before.CancelAsync();
        using var typing = _typing = new CancellationTokenSource();
        var ct = typing.Token;
        _moved = _openWhenShown = false;
        try
        {
            if (text.Length < GlobalSearch.MinLetters)
            {
                var recent = text.Length == 0 ? Recent() : [];
                Show(recent, inOrder: true);
                ShowsRecent = recent.Count > 0;
                Note = ShowsRecent ? "" : ShellText.SearchKeepTyping;
                _shownFor = text;
                return;
            }

            await Task.Delay(Rest, ct);
            var stored = Task.Run(() => _search.InDatabaseAsync(text, ct), ct);
            var found  = SearchRank.Best(_pages.Select(p => p with { Rank = SearchRank.Of(p.Name, text) }), GlobalSearch.PerKind).ToList();
            found.AddRange(await Task.Run(() => _search.InGameDataAsync(text, ct), ct));
            ct.ThrowIfCancellationRequested();
            ShowsRecent = false;
            Note = "";
            Show(found);

            found.AddRange(await stored);
            ct.ThrowIfCancellationRequested();
            if (_moved) Add(found.Where(f => !Rows.Any(r => r.Found.IsSame(f))), inEve: false);
            else Show(found);
            _shownFor = text;
            if (_openWhenShown) { OpenSelected(); if (Rows.Count > 0) return; }
            if (text.Length < GlobalSearch.MinLettersEve) { Note = found.Count == 0 ? ShellText.SearchNothing : ""; return; }

            Note = ShellText.SearchAskingEve;
            await Task.Delay(RestEve, ct);
            var eve = await Task.Run(() => _search.InEveAsync(text, found, ct), ct);
            ct.ThrowIfCancellationRequested();
            Add(eve.Found, inEve: true);
            Note = eve.Problem switch
            {
                EveSearchProblem.NoCharacter => string.Format(ShellText.SearchNoCharacter, GlobalSearch.Scope),
                EveSearchProblem.NoAnswer    => ShellText.SearchEveNoAnswer,
                _                            => Rows.Count == 0 ? ShellText.SearchNothing : "",
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* overtaken by more typing */ }
        catch (Exception ex)
        {
            _errors.Log(nameof(GlobalSearchViewModel), "searching", ex);
            Note = string.Format(CommonText.ErrorWithMessage, ex.Message);
            _shownFor = text;   // what was found before it failed can still be opened
            if (_openWhenShown) OpenSelected();
        }
        finally { if (_typing == typing) _typing = null; }
    }

    /// <summary>The list anew, the kind with the best match first, and the first line selected.</summary>
    private void Show(IReadOnlyList<Found> found, bool inOrder = false)
    {
        Rows.Clear();
        if (inOrder)
            foreach (var f in found) Rows.Add(new FoundRow(f, Rows.Count == 0 ? ShellText.SearchRecent : null));
        else Add(found, inEve: false);
        if (Rows.Count > 0) Rows[0].IsSelected = true;
    }

    private void Add(IEnumerable<Found> found, bool inEve)
    {
        foreach (var kind in found.GroupBy(f => f.Kind).OrderBy(g => g.Min(f => f.Rank)).ThenBy(g => g.Key))
        {
            string? heading = inEve ? string.Format(ShellText.SearchInEve, NameOf(kind.Key)) : NameOf(kind.Key);
            foreach (var f in kind)
            {
                Rows.Add(new FoundRow(f, heading) { IsSelected = Rows.Count == 0 });
                heading = null;
            }
        }
    }

    public static string NameOf(FoundKind kind) => kind switch
    {
        FoundKind.Tool           => ShellText.SearchKindTools,
        FoundKind.SettingsPage   => ShellText.SearchKindSettings,
        FoundKind.MyCharacter    => ShellText.SearchKindMyCharacters,
        FoundKind.MyCorporation  => ShellText.SearchKindMyCorporations,
        FoundKind.Item           => ShellText.SearchKindItems,
        FoundKind.SolarSystem    => ShellText.SearchKindSystems,
        FoundKind.Constellation  => ShellText.SearchKindConstellations,
        FoundKind.Region         => ShellText.SearchKindRegions,
        FoundKind.Station        => ShellText.SearchKindStations,
        FoundKind.Structure      => ShellText.SearchKindStructures,
        FoundKind.Plan           => ShellText.SearchKindPlans,
        FoundKind.Pilot          => ShellText.SearchKindPilots,
        FoundKind.Corporation    => ShellText.SearchKindCorporations,
        FoundKind.Alliance       => ShellText.SearchKindAlliances,
        FoundKind.PublicContract => ShellText.SearchKindPublicContracts,
        _                        => ShellText.SearchKindContracts,
    };

    // ── Choosing ─────────────────────────────────────────────────────────────

    public void Select(FoundRow row)
    {
        _moved = true;
        foreach (var r in Rows) r.IsSelected = r == row;
        this.RaisePropertyChanged(nameof(Selected));
    }

    /// <summary>The line above or below; past an end, the other one.</summary>
    public void Move(int by)
    {
        if (Rows.Count == 0) return;
        var at = Selected is { } now ? Rows.IndexOf(now) : by > 0 ? -1 : 0;
        Select(Rows[(at + by + Rows.Count) % Rows.Count]);
    }

    /// <summary>Opens the line selected; when Enter came before the results of what was typed, the first of them once they are there.</summary>
    public void OpenSelected()
    {
        if (_shownFor != Text.Trim()) { _openWhenShown = true; return; }
        if (Selected is { } row) Open(row);
    }

    public void Open(FoundRow row)
    {
        Remember(row.Found);
        Opened?.Invoke();
        _open(row.Found);
    }

    // ── What was opened last, on this PC ─────────────────────────────────────

    private static List<Found> Recent()
    {
        try { return JsonSerializer.Deserialize<List<Found>>(UiState.Get(UiState.SearchRecent) ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private static void Remember(Found found) =>
        UiState.Set(UiState.SearchRecent, JsonSerializer.Serialize(Recent().Where(r => !r.IsSame(found)).Prepend(found).Take(MaxRecent)));

    private void ClearRecent()
    {
        UiState.Set(UiState.SearchRecent, null);
        Rows.Clear();
        ShowsRecent = false;
        Note = ShellText.SearchKeepTyping;
    }
}
