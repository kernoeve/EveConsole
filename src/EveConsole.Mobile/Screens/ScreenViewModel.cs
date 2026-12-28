using Avalonia.Threading;
using Avalonia.Media.Imaging;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Mobile;

/// <summary>A screen as the PC describes it, or one of its pages.</summary>
public sealed class ScreenViewModel : PageViewModel
{
    private static readonly TimeSpan AskEvery = TimeSpan.FromMinutes(1), AskSoon = TimeSpan.FromSeconds(2), StillGood = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan TypingStops = TimeSpan.FromMilliseconds(500);

    private readonly DispatcherTimer _clock;
    private readonly string? _page;
    private ScreenReply? _shown;
    private string? _show;
    private readonly Dictionary<string, string> _picks;
    private string _found = "";
    private int _asked;
    /// <summary>⚠️ Not <see cref="PageViewModel.IsLoading"/>: that stays on while the PC is at it, which is just when to ask again.</summary>
    private bool _isAsking;
    private DateTimeOffset _due = DateTimeOffset.MinValue, _typed = DateTimeOffset.MaxValue;

    public ScreenViewModel(PhoneViewModel app, string screen, string name, string? page = null) : base(app)
    {
        Screen  = screen;
        _page   = page;
        Title   = name;
        HasBack = page is not null;
        _picks  = app.Store.Picks(screen, page);
        _clock  = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick()) { IsEnabled = false };
        if (app.Store.Screen(screen, KeptAs, page) is { } kept) Show(kept);
    }

    public string Screen { get; }
    /// <summary>As a row or a notification names it.</summary>
    internal string Path => _page is null ? Screen : $"{Screen}/{_page}";

    /// <summary>Another answer has come, for what was opened from it.</summary>
    internal event Action? Answered;
    internal ScreenReply? Shown => _shown;

    /// <summary>What it shows, for keeping: each of the choices, and each of what can be picked, has its own.</summary>
    private string? KeptAs => _picks.Count == 0 ? _show : $"{_show}\n{string.Join('\n', _picks.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}:{p.Value}"))}";

    public override void InFront(bool yes)
    {
        _clock.IsEnabled = yes;
        if (yes) Tick();
    }

    private void Tick()
    {
        CountDown();
        var now = AppClock.UtcNow;
        if (now >= _typed) { _typed = DateTimeOffset.MaxValue; _found = FindText.Trim(); _ = RefreshAsync(); }
        else if (now >= _due && !_isAsking && !IsRemoved) _ = RefreshAsync();
    }

    public override async Task RefreshAsync(bool fresh = false)
    {
        if (App.Client is not { } client || IsRemoved) return;
        var mine = ++_asked;
        var ask  = new ScreenAsk(_show, _found, _page, fresh, _picks.Count > 0 ? new Dictionary<string, string>(_picks) : null);
        var kept = KeptAs;
        IsLoading = _isAsking = true;
        try
        {
            var reply = await Task.Run(() => client.ScreenAsync(Screen, ask));
            if (mine != _asked) return;   // something else was chosen since
            if (_found.Length == 0) App.Store.Keep(Screen, kept, _page, reply);
            Warning = "";
            _due = AppClock.UtcNow + (reply.MoreSoon ? AskSoon : reply.AskAgain is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : AskEvery);
            Show(reply);
            Answered?.Invoke();
        }
        catch (CompanionException ex)
        {
            if (mine != _asked) return;
            _due = AppClock.UtcNow + AskEvery;
            Fail(ex);
        }
        catch (ObjectDisposedException) { /* NOSONAR - the phone was disconnected while it was asking */ }
        finally { if (mine == _asked) (_isAsking, IsLoading) = (false, _shown?.MoreSoon == true && Warning.Length == 0); }
    }

    private void Show(ScreenReply reply)
    {
        _shown  = reply;
        Status  = string.Format(MobileText.UpdatedAt, PhoneViewModel.When(reply.At));
        Note    = reply.Note ?? "";
        FromEnd = reply.FromEnd;
        CanFind = reply.Find is not null;
        Write   = reply.Write;
        if (reply.Title is { Length: > 0 } title) Title = title;

        var choices = reply.Choices ?? [];
        if (!choices.Select(c => c.Id).SequenceEqual(Choices.Select(c => c.Id)))
        {
            Choices.Clear();
            foreach (var c in choices) Choices.Add(new(c.Id, c.Name, ChooseAsync));
            Changed(nameof(HasChoices));
        }
        for (var i = 0; i < choices.Count; i++) (Choices[i].Name, Choices[i].IsChosen) = (choices[i].Name, choices[i].Id == (_show ?? reply.Show));
        ShowPicks();
        List();
    }

    private void ShowPicks()
    {
        Picks.Clear();
        if (_shown is not { } reply) return;
        if (reply.Choices is { Count: > MostChoices } many)
        {
            var chosen = _show ?? reply.Show;
            Picks.Add(new("", many.FirstOrDefault(c => c.Id == chosen)?.Name, () => App.Push(new PickViewModel(App, Title, many, chosen, c => { if (c.Id != chosen) { Turn(c.Id); ShowPicks(); _ = RefreshAsync(); } }))));
        }
        foreach (var pick in reply.Picks ?? [])
        {
            // What was picked a moment ago, before the PC has said anything to it.
            var picked = pick.Options.FirstOrDefault(o => o.Id == (_picks.GetValueOrDefault(pick.Id) ?? pick.Picked));
            Picks.Add(new(pick.Name, picked?.Name, () => App.Push(new PickViewModel(App, pick.Name, pick.Options, picked?.Id, c => Pick(pick.Id, c.Id)))));
        }
        Changed(nameof(HasPicks));
    }

    private void Pick(string what, string id)
    {
        if (_picks.GetValueOrDefault(what) == id) return;
        _picks[what] = id;
        App.Store.Keep(Screen, _page, _picks);
        Offset = 0;
        if (App.Store.Screen(Screen, KeptAs, _page) is { } kept) Show(kept);
        else { Items.Clear(); (Note, Empty) = ("", ""); ShowPicks(); }
        _ = RefreshAsync();
    }

    private void List()
    {
        if (_shown is not { } reply) return;
        var here = reply.Find == "here" && FindText.Trim().Length > 0;
        var sections = (here ? ItemMaker.With(reply.Sections, FindText) : reply.Sections).ToList();
        Show(sections);
        Empty = sections.Exists(s => s.Rows.Count > 0) ? "" : here ? MobileText.NothingFound : reply.Empty ?? "";
    }

    /// <summary>One of the things it can show, before or after it is known to.</summary>
    internal void Choose(string show)
    {
        if (_show == show) return;
        Turn(show);
    }

    private Task ChooseAsync(ChoiceVm choice)
    {
        if (choice.IsChosen) return Task.CompletedTask;
        Turn(choice.Id);
        return RefreshAsync();
    }

    private void Turn(string show)
    {
        foreach (var c in Choices) c.IsChosen = c.Id == show;
        _show  = show;
        Offset = 0;
        // What it last had of that is shown until there is newer.
        if (App.Store.Screen(Screen, KeptAs, _page) is { } kept) Show(kept);
        else Items.Clear();
    }

    protected override void Found()
    {
        if (_shown?.Find == "pc") _typed = AppClock.UtcNow + TypingStops;
        else List();
    }

    internal override void Open(ScreenRow row)
    {
        if (row.Opens is { } opens) App.Go(opens, row.Title);
        else App.Push(new RowViewModel(App, this, row));
    }

    internal override Task<Bitmap?> PictureAsync(ScreenImage image, bool whole) =>
        App.Client is { } client ? Pictures.OfAsync(client, Screen, image.Of, whole) : Task.FromResult<Bitmap?>(null);

    /// <summary>Does something to a row, asking first where the PC says to. False when it was not done.</summary>
    internal override async Task<bool> ActAsync(string on, RowAction action)
    {
        if (action.Ask is { } ask && !await App.AskAsync(ask, action.Name)) return false;
        return await DoAsync(new(on, action.Id));
    }

    protected override async Task SendAsync()
    {
        var text = Written.Trim();
        if (Write is not { } write || text.Length == 0) return;
        IsAtEnd = true;   // what one says oneself is seen, however far up one was
        if (await DoAsync(new(_page ?? "", write.Action, text))) Written = "";
    }

    private async Task<bool> DoAsync(ActRequest what)
    {
        if (App.Client is not { } client) return false;
        try
        {
            var done = await Task.Run(() => client.ActAsync(Screen, what));
            if (done.Say is { Length: > 0 } say) await App.TellAsync(say);
            if (done.Failed) return false;
        }
        catch (CompanionException ex)
        {
            Fail(ex);
            // It went away in the meantime: what there is now is shown.
            if (ex.Problem == CompanionProblem.Gone) { var said = Warning; await RefreshAsync(); Warning = said; }
            return false;
        }
        await RefreshAsync();
        return true;
    }
}

/// <summary>One row's own page: all there is to it, and what can be done.</summary>
public sealed class RowViewModel : PageViewModel
{
    private readonly ScreenViewModel _from;
    private readonly DispatcherTimer _clock;
    private ScreenRow _row;

    public RowViewModel(PhoneViewModel app, ScreenViewModel from, ScreenRow row) : base(app)
    {
        (_from, _row) = (from, row);
        HasBack = true;
        _clock  = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => CountDown()) { IsEnabled = false };
        Show(row);
    }

    public override bool CanRefresh => false;

    public override void InFront(bool yes)
    {
        _clock.IsEnabled = yes;
        _from.Answered  -= Newer;
        if (yes) _from.Answered += Newer;
        // The list behind it goes on being asked for: this is a part of it.
        _from.InFront(yes);
    }

    private void Show(ScreenRow row)
    {
        _row   = row;
        Title  = _from.Title;
        Status = _from.Status;
        var sections = new List<ScreenSection> { new("", [row with { Actions = null, More = null, Opens = null }]) };
        if (row is { Id: { } on, Actions: { } actions } && actions.Any(a => !a.Quick)) sections.Add(new("", [], Id: on, Actions: [.. actions.Where(a => !a.Quick)]));
        Show(sections.Concat(row.More ?? []));
    }

    /// <summary>The same row in the list as it is now, or null when it is no longer there.</summary>
    private ScreenRow? Again() => _from.Shown?.Sections.SelectMany(s => s.Rows).FirstOrDefault(r => _row.Id is { } id ? r.Id == id : r.Title == _row.Title && r.Picture == _row.Picture && r.Until == _row.Until);

    private void Newer()
    {
        Warning = _from.Warning;
        if (Again() is { } row) Show(row);
    }

    internal override void Open(ScreenRow row)
    {
        if (row.Opens is not null) _from.Open(row);
        else if (row.More is { Count: > 0 }) App.Push(new RowViewModel(App, _from, row));
    }

    internal override async Task<bool> ActAsync(string on, RowAction action)
    {
        var done = await _from.ActAsync(on, action);
        Warning = _from.Warning;
        // Dealt with, and off the list it was opened from: back to that.
        if (done && Again() is null && App.Screen == this) App.Back();
        return done;
    }
}

/// <summary>Every screen there is.</summary>
public sealed class MoreViewModel : Observable
{
    public MoreViewModel(PhoneViewModel app, IEnumerable<MenuEntry> screens)
    {
        Groups = [.. screens.GroupBy(s => s.Group ?? "").Select(g => new MenuGroupVm(g.Key, [.. g.Select(s => new TabVm(s.Id, s.Name, Icons.Of(s.Icon), () => app.Go(s.Id, s.Name)))]))];
        Connection = new("", MobileText.PhoneSettings, Icons.Of("settings"), app.ShowConnection);
    }

    public IReadOnlyList<MenuGroupVm> Groups { get; }
    public bool NoScreens => Groups.Count == 0;
    public TabVm Connection { get; }
}

/// <summary>The screens under one heading of the menu. An EVE Console from before there were headings has them all under none.</summary>
public sealed record MenuGroupVm(string Name, IReadOnlyList<TabVm> Screens)
{
    public bool HasName => Name.Length > 0;
}

/// <summary>A way to a screen: at the bottom, or in the menu.</summary>
public sealed class TabVm(string id, string name, Avalonia.Media.Geometry icon, Action choose) : Observable
{
    public string Id   => id;
    public string Name => name;
    public Avalonia.Media.Geometry Icon => icon;
    public Tap Choose { get; } = new(choose);

    private bool _isChosen;
    public bool IsChosen { get => _isChosen; set => Set(ref _isChosen, value); }
}

/// <summary>Drawings by the PC's names for them, 24 by 24, in lines.</summary>
internal static class Icons
{
    private static readonly Dictionary<string, string> Drawn = new(StringComparer.Ordinal)
    {
        ["home"]      = "M4,11 L12,4 L20,11 M6,9.5 L6,20 L18,20 L18,9.5",
        ["more"]      = "M4,6 L20,6 M4,12 L20,12 M4,18 L20,18",
        ["settings"]  = "M3,7 L13,7 M18,7 L21,7 M3,17 L6,17 M11,17 L21,17 M13,7 A2.5,2.5 0 1 1 18,7 A2.5,2.5 0 1 1 13,7 M6,17 A2.5,2.5 0 1 1 11,17 A2.5,2.5 0 1 1 6,17",
        ["alarm"]     = "M12,3 A6,6 0 0 1 18,9 L18,14 L20,17 L4,17 L6,14 L6,9 A6,6 0 0 1 12,3 M10,20 L14,20",
        ["checklist"] = "M4,6 L5.5,7.5 L8,4.5 M4,13 L5.5,14.5 L8,11.5 M4,20 L5.5,21.5 L8,18.5 M12,6 L20,6 M12,13 L20,13 M12,20 L20,20",
        ["factory"]   = "M3,20 L3,10 L9,14 L9,10 L15,14 L15,4 L20,4 L20,20 Z M7,17 L8,17 M12,17 L13,17",
        ["people"]    = "M9,11 A3.5,3.5 0 1 1 9.01,11 M3,20 A6,6 0 0 1 15,20 M16,5 A3,3 0 0 1 16,11 M17,14 A5,5 0 0 1 21,19",
        ["tag"]       = "M4,4 L12,4 L20,12 L12,20 L4,12 Z M8,8 L8.01,8",
        ["chart"]     = "M4,4 L4,20 L20,20 M7,15 L11,10 L14,13 L20,6",
        ["bars"]      = "M4,20 L20,20 M7,20 L7,12 M12,20 L12,5 M17,20 L17,9",
        ["wallet"]    = "M4,7 L20,7 L20,19 L4,19 Z M4,7 L15,4 L16,7 M16,13 L17,13",
        ["planet"]    = "M12,5 A7,7 0 1 1 11.99,5 M5.5,15 C2,18 3,20 8,18 C13,16 20,11 21.5,7.5 C22,5.5 20,5.5 17,7",
        ["structure"] = "M12,3 L12,8 M8,8 L16,8 L18,13 L6,13 Z M9,13 L9,20 L15,20 L15,13 M4,20 L20,20",
        ["bell"]      = "M4,5 L20,5 L20,16 L13,16 L8,20 L8,16 L4,16 Z M8,9 L16,9 M8,12 L13,12",
        ["chat"]      = "M12,4 A8,7 0 1 1 7,16.5 L4,20 L4.5,14 A8,7 0 0 1 12,4 M8.5,11 L8.51,11 M12,11 L12.01,11 M15.5,11 L15.51,11",
        ["agent"]     = "M6,8 L18,8 L18,18 L6,18 Z M12,8 L12,4 M9.5,12.5 L9.51,12.5 M14.5,12.5 L14.51,12.5 M10,15.5 L14,15.5 M3,12 L3,15 M21,12 L21,15",
        ["item"]      = "M12,3 L20,7.5 L20,16.5 L12,21 L4,16.5 L4,7.5 Z M4,7.5 L12,12 L20,7.5 M12,12 L12,21",
        ["mail"]      = "M3,6 L21,6 L21,18 L3,18 Z M3,7 L12,13 L21,7",
        ["skull"]     = "M12,4 A7,7 0 0 1 16,16.5 L16,20 L8,20 L8,16.5 A7,7 0 0 1 12,4 M9.5,11 L9.51,11 M14.5,11 L14.51,11 M12,17 L12,20",
        ["contract"]  = "M6,3 L15,3 L19,7 L19,21 L6,21 Z M15,3 L15,7 L19,7 M9,12 L16,12 M9,16 L16,16",
        ["truck"]     = "M3,6 L14,6 L14,16 L3,16 Z M14,10 L18,10 L21,13 L21,16 L14,16 M7,18.5 L7.01,18.5 M17,18.5 L17.01,18.5",
        ["store"]     = "M4,9 L5.5,4 L18.5,4 L20,9 Z M5,9 L5,20 L19,20 L19,9 M10,20 L10,14 L14,14 L14,20",
        ["scales"]    = "M12,4 L12,20 M7,20 L17,20 M5,7 L19,7 M5,7 L2.5,13 L7.5,13 Z M19,7 L16.5,13 L21.5,13 Z",
        ["boxes"]     = "M4,13 L11,13 L11,20 L4,20 Z M13,13 L20,13 L20,20 L13,20 Z M8.5,4 L15.5,4 L15.5,11 L8.5,11 Z",
        ["shield"]    = "M12,3 L19,6 L19,12 C19,16.5 16,19.5 12,21 C8,19.5 5,16.5 5,12 L5,6 Z",
        ["book"]      = "M4,5 L10,5 L12,7 L14,5 L20,5 L20,18 L14,18 L12,20 L10,18 L4,18 Z M12,7 L12,20",
        ["ship"]      = "M12,3 L15,10 L20,16 L15,16 L13.5,20 L10.5,20 L9,16 L4,16 L9,10 Z M12,9 L12,13",
        ["blueprint"] = "M4,4 L20,4 L20,20 L4,20 Z M4,9 L20,9 M9,9 L9,20 M13,13 L17,13 M13,16 L17,16",
        ["trend"]     = "M3,17 L9,11 L13,15 L21,7 M15.5,7 L21,7 L21,12.5",
        ["swap"]      = "M4,8 L19,8 M15,4 L19,8 L15,12 M20,16 L5,16 M9,12 L5,16 L9,20",
        ["eye"]       = "M2,12 C6,5.5 18,5.5 22,12 C18,18.5 6,18.5 2,12 M12,9 A3,3 0 1 1 11.99,9",
        ["map"]       = "M6,6 L17,5 M6,6 L10,14 M17,5 L10,14 M10,14 L18,18 M4.5,6 A1.5,1.5 0 1 1 7.5,6 A1.5,1.5 0 1 1 4.5,6 M15.5,5 A1.5,1.5 0 1 1 18.5,5 A1.5,1.5 0 1 1 15.5,5 M8.5,14 A1.5,1.5 0 1 1 11.5,14 A1.5,1.5 0 1 1 8.5,14 M16.5,18 A1.5,1.5 0 1 1 19.5,18 A1.5,1.5 0 1 1 16.5,18",
        ["medal"]     = "M12,10 A5,5 0 1 1 11.99,10 M9,10.5 L6,3 M15,10.5 L18,3 M10,3 L12,8 L14,3",
        ["gauge"]     = "M4,18 A9,9 0 1 1 20,18 M12,14 L16.5,9 M12,14 L12.01,14 M4,18 L6,17 M20,18 L18,17",
        ["swords"]    = "M4,4 L16,16 M20,4 L8,16 M13.5,18.5 L18.5,13.5 M5.5,13.5 L10.5,18.5 M16.5,16.5 L20,20 M7.5,16.5 L4,20",
        ["search"]    = "M10,4 A6,6 0 1 1 9.99,4 M14.5,14.5 L20.5,20.5",
        ["unknown"]   = "M5,5 L19,5 L19,19 L5,19 Z",
    };

    private static readonly Dictionary<string, Avalonia.Media.Geometry> Made = [];

    public static Avalonia.Media.Geometry Of(string name)
    {
        if (!Drawn.ContainsKey(name)) name = "unknown";
        return Made.TryGetValue(name, out var made) ? made : Made[name] = Avalonia.Media.Geometry.Parse(Drawn[name]);
    }
}
