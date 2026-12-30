using System.Globalization;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;
using Avalonia.Threading;

namespace EveConsole.Mobile;

/// <summary>The app: which screen is up, and the EVE Console it is connected to.</summary>
public sealed class PhoneViewModel : Observable, IDisposable
{
    private readonly IPhone _phone;
    private readonly PhoneStore _store;
    private readonly CultureInfo _phoneLanguage = CultureInfo.CurrentUICulture;
    private CompanionClient? _client;

    public PhoneViewModel(IPhone phone)
    {
        _phone = phone;
        _store = new(phone.DataFolder);
        Pictures.Folder = Path.Combine(phone.DataFolder, "pictures");
        Yes = new(() => Answer(true));
        No  = new(() => Answer(false));
        Unlock = new(UnlockAsync);
        Updates = new(this);
        _phone.Moved += OnMoved;
        _isLocked = _store.Lock && _store.Server() is not null;
        if (_store.Server() is { } server) Connect(server);
        else { Speak(_phoneLanguage); _screen = new WelcomeViewModel(this); }
    }

    private object? _screen;
    public object? Screen
    {
        get => _screen;
        private set
        {
            var was = _screen;
            if (!Set(ref _screen, value)) return;
            (was as IShown)?.InFront(false);
            if (_isSeen) (value as IShown)?.InFront(true);
            MarkOnScreen();
            MarkTab();
        }
    }

    private void MarkOnScreen() => NewsWatch.OnScreen = _isSeen && _screen is ScreenViewModel s ? s.Path : "";

    /// <summary>The interface is in another language now: what is on screen has to be made anew.</summary>
    public event Action? LanguageChanged;

    public CompanionClient? Client => _client;
    public PhoneStore Store => _store;
    public IPhone Phone => _phone;
    public AppUpdates Updates { get; }

    public void Dispose()
    {
        _phone.Moved -= OnMoved;
        _client?.Dispose();
    }

    // ── Going about ──────────────────────────────────────────────────────────

    /// <summary>The phone's back button. False when there is nothing to go back to, and the app closes.</summary>
    public bool Back()
    {
        if (IsLocked) return false;
        if (Question is not null) { Answer(false); return true; }
        if (_client is null)
        {
            if (Screen is not (ConfirmViewModel or AddressViewModel)) return false;
            (Screen as AddressViewModel)?.Stop();
            Screen = new WelcomeViewModel(this);
            return true;
        }
        if (_under.TryPop(out var under)) { Screen = under; return true; }
        if (Screen == _home) return false;
        ShowHome();
        return true;
    }

    /// <summary>What is behind the screen that is up, the one to go back to first.</summary>
    private readonly Stack<object> _under = [];
    private readonly Dictionary<string, ScreenViewModel> _screens = [];
    private OverviewViewModel? _home;
    private IReadOnlyList<MenuEntry> _menu = [];

    public void ShowHome() => ShowRoot(_home ??= new OverviewViewModel(this));
    public void ShowConnection() => Push(new ConnectionViewModel(this));

    private void ShowRoot(object screen)
    {
        _under.Clear();
        Screen = screen;
    }

    /// <summary>Another screen on top of this one.</summary>
    public void Push(object screen)
    {
        if (Screen is { } now) _under.Push(now);
        Screen = screen;
    }

    public bool Has(string opens) => _menu.Any(s => s.Id == opens.Split(['/', '?'], 2)[0]);

    /// <summary>On to one of the PC's screens, a page of one, or one of the things it can show: "orders", "characters/90000001", "alarms?history".</summary>
    /// <param name="name">What it is called until the PC says.</param>
    public void Go(string opens, string name = "")
    {
        if (!Has(opens)) return;
        if (opens.Split('/', 2) is [var screen, var page]) Push(new ScreenViewModel(this, screen, name, page));
        else
        {
            var parts = opens.Split('?', 2);
            var whole = Of(_menu.First(s => s.Id == parts[0]));
            if (parts.Length > 1) whole.Choose(parts[1]);
            // One with a place of its own at the bottom is there, and not on top of the Overview.
            if (Screen == _home && Tabs.Any(t => t.Id == whole.Screen)) ShowRoot(whole);
            else Push(whole);
        }
    }

    /// <summary>From outside the app: the page a notification is about, with the way back to the Overview.</summary>
    public void GoFromOutside(string opens)
    {
        if (_client is null || Screen is ConfirmViewModel) return;
        Answer(false);
        ShowHome();
        Go(opens);
    }

    private ScreenViewModel Of(MenuEntry entry) =>
        _screens.TryGetValue(entry.Id, out var screen) ? screen : _screens[entry.Id] = new ScreenViewModel(this, entry.Id, entry.Name);

    /// <summary>⚠️ Not before there is a screen: the phone starts the app behind the scenes too, for its notifications.</summary>
    private bool _isInFront;
    /// <summary>The app came to the front, or went behind another. It asks nothing while nobody looks.</summary>
    public void InFront(bool yes)
    {
        if (_isInFront == yes) return;
        _isInFront = yes;
        if (!yes) _left = AppClock.UtcNow;
        else if (_client is not null && _store.Lock && AppClock.UtcNow - _left > LockAfter) IsLocked = true;
        See();
        if (yes && IsLocked) _ = UnlockAsync();
    }

    /// <summary>⚠️ In front and not locked: what nobody can see is not read, and what came in is not kept from its owner.</summary>
    private bool _isSeen;
    private void See()
    {
        if (_isSeen == (_isInFront && !_isLocked)) return;
        _isSeen = !_isSeen;
        MarkOnScreen();
        (Screen as IShown)?.InFront(_isSeen);
        if (!_isSeen) return;
        _ = AskMenuAsync();
        _ = Updates.LookAsync();
    }

    // ── The lock ─────────────────────────────────────────────────────────────

    /// <summary>Away for less than this, a look at another app say, it is not asked for again.</summary>
    public static TimeSpan LockAfter { get; set; } = TimeSpan.FromMinutes(1);
    private DateTimeOffset _left = DateTimeOffset.MaxValue;
    private bool _isUnlocking;

    private bool _isLocked;
    /// <summary>Nothing is shown until the phone's owner has shown that it is them.</summary>
    public bool IsLocked { get => _isLocked; private set { if (Set(ref _isLocked, value)) See(); } }
    public Tap Unlock { get; }

    private async Task UnlockAsync()
    {
        // ⚠️ Asking may itself put the app behind and in front again.
        if (_isUnlocking) return;
        _isUnlocking = true;
        try
        {
            // A phone whose own lock was taken off since has nothing to ask for, and is open to whoever holds it anyway.
            if (!_phone.CanLock || await _phone.UnlockAsync(MobileText.UnlockTitle)) IsLocked = false;
        }
        finally { _isUnlocking = false; }
    }

    // ── What is at the bottom ────────────────────────────────────────────────

    /// <summary>As many of the PC's screens as there is room for beside the Overview and the menu of all of them.</summary>
    private const int AtTheBottom = 3;

    public IReadOnlyList<TabVm> Tabs { get; private set; } = [];
    public bool HasTabs => Tabs.Count > 0 && _client is not null && Screen is not ConfirmViewModel;

    private void ShowMenu(IReadOnlyList<MenuEntry> menu)
    {
        _menu = menu;
        Tabs =
        [
            new("", MobileText.Overview, Icons.Of("home"), ShowHome),
            .. menu.Take(AtTheBottom).Select(s => new TabVm(s.Id, s.Short ?? s.Name, Icons.Of(s.Icon), () => ShowRoot(Of(s)))),
            new("more", MobileText.More, Icons.Of("more"), () => ShowRoot(new MoreViewModel(this, _menu.Skip(AtTheBottom)))),
        ];
        Changed(nameof(Tabs));
        MarkTab();
    }

    private void MarkTab()
    {
        var root = _under.Count > 0 ? _under.Last() : Screen;
        var id   = root switch { OverviewViewModel => "", ScreenViewModel s => s.Screen, _ => "more" };
        if (!Tabs.Any(t => t.Id == id)) id = "more";
        foreach (var t in Tabs) t.IsChosen = t.Id == id;
        Changed(nameof(HasTabs));
    }

    /// <summary>Which screens the PC has: more of them, after an update of it.</summary>
    private async Task AskMenuAsync()
    {
        if (_client is not { } client) return;
        try
        {
            var menu = await Task.Run(() => client.MenuAsync());
            if (client != _client || menu.Screens.SequenceEqual(_menu)) return;
            _store.Keep(menu);
            ShowMenu(menu.Screens);
            if (Screen is MoreViewModel) ShowRoot(new MoreViewModel(this, _menu.Skip(AtTheBottom)));
        }
        catch (CompanionException) { /* NOSONAR - what is on screen says what is the matter; an EVE Console from before there were screens has none */ }
        catch (ObjectDisposedException) { /* NOSONAR - the phone was disconnected while it was asking */ }
    }

    // ── Asking ───────────────────────────────────────────────────────────────

    private TaskCompletionSource<bool>? _answer;
    private string? _question;
    /// <summary>Over whatever is on screen, until it is answered.</summary>
    public string? Question { get => _question; private set => Set(ref _question, value); }
    public string QuestionYes { get; private set; } = "";
    public bool   HasNo { get; private set; }
    public Tap Yes { get; }
    public Tap No  { get; }

    public Task<bool> AskAsync(string question, string yes) => PutAsync(question, yes, true);
    public Task TellAsync(string what) => PutAsync(what, MobileText.Ok, false);

    private Task<bool> PutAsync(string question, string yes, bool hasNo)
    {
        Answer(false);
        _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        (QuestionYes, HasNo) = (yes, hasNo);
        Changed(nameof(QuestionYes));
        Changed(nameof(HasNo));
        Question = question;
        return _answer.Task;
    }

    private void Answer(bool yes)
    {
        Question = null;
        _answer?.TrySetResult(yes);
        _answer = null;
    }

    // ── Connecting ───────────────────────────────────────────────────────────

    /// <summary>A link opened from outside the app. ⚠️ Asked about first: a web page can open one too.</summary>
    public void Open(string? text)
    {
        if (PairingLink.Read(text) is { } link) Screen = new ConfirmViewModel(this, link);
    }

    /// <summary>Has the phone let in and shows the Overview, or says what is in the way.</summary>
    /// <returns>What is in the way, or "".</returns>
    public async Task<string> PairAsync(PairingLink link)
    {
        PairedServer server;
        try
        {
            // The key is made in the phone's secure hardware the first time, which takes a moment.
            server = await Task.Run(() => CompanionClient.PairAsync(link, _phone.Key, _phone.Name, _phone.Platform));
        }
        catch (CompanionException ex) { return Problem(ex.Problem, pairing: true); }
        LetIn(server);
        return "";
    }

    /// <summary>A PC has let this phone in.</summary>
    public void LetIn(PairedServer server)
    {
        // Another EVE Console, or the same with a new code: what its owner wants to be told of is as it was.
        var (wishes, locked) = (_store.Wishes(), _store.Lock);
        _store.Forget();
        _store.Keep(server);
        if (wishes is not null) _store.Keep(wishes);
        _store.Lock = locked;
        Connect(server);
    }

    public void ShowAddress() => Screen = new AddressViewModel(this);

    private void OnMoved() => _client?.Moved();

    private void Connect(PairedServer server)
    {
        Clear();
        _client = new CompanionClient(server, _phone.Key);
        _client.ServerChanged += to => OnUi.Post(() =>
        {
            _store.Keep(to);
            if (!Speak(LanguageOf(to))) return;
            ShowMenu(_menu);
            LanguageChanged?.Invoke();
        });
        var other = Speak(LanguageOf(server));
        ShowMenu(_store.Menu()?.Screens ?? []);
        ShowHome();
        if (_isInFront) _ = AskMenuAsync();
        if (_store.Wishes() is { Any: true }) _phone.Watch(true);
        if (other) LanguageChanged?.Invoke();
    }

    /// <summary>The phone forgets the EVE Console it belongs to.</summary>
    /// <returns>False when the PC could not be told, and still has the phone on its list.</returns>
    public async Task<bool> LeaveAsync()
    {
        var told = true;
        if (_client is { } client)
        {
            try { await Task.Run(() => client.LeaveAsync()); }
            catch (CompanionException ex) { told = ex.Problem == CompanionProblem.Removed; }
        }
        Forget(told ? "" : MobileText.LeftUntold);
        return told;
    }

    public void Forget(string say)
    {
        _store.Forget();
        IsLocked = false;
        _phone.Watch(false);
        Clear();
        var other = Speak(_phoneLanguage);
        Screen = new WelcomeViewModel(this) { Message = say };
        if (other) LanguageChanged?.Invoke();
    }

    /// <summary>Nothing of the EVE Console it was connected to is left on screen.</summary>
    private void Clear()
    {
        Answer(false);
        (Screen as IShown)?.InFront(false);
        _under.Clear();
        _screens.Clear();
        _home = null;
        _menu = [];
        Tabs  = [];
        Changed(nameof(Tabs));
        _client?.Dispose();
        _client = null;
    }

    // ── Words ────────────────────────────────────────────────────────────────

    /// <summary>The PC's language, which the alerts it sends are in; the phone's own before there is a PC.</summary>
    private static CultureInfo LanguageOf(PairedServer server)
    {
        try { return CultureInfo.GetCultureInfo(server.Info.Language); }
        catch (CultureNotFoundException) { return CultureInfo.CurrentUICulture; }
    }

    private static bool Speak(CultureInfo language)
    {
        var other = MobileText.Culture?.Name != language.Name;
        MobileText.Culture = language;
        return other;
    }

    /// <summary>What is in the way, on a screen that shows what it last had.</summary>
    public string ProblemNow(CompanionProblem problem) =>
        problem == CompanionProblem.Unreachable ? string.Format(MobileText.CannotReach, _client?.Server.Info.Name) : Problem(problem);

    /// <summary>The time for today, the date with it for anything older: this may be from last week.</summary>
    public static string When(DateTimeOffset at)
    {
        var here = at.ToLocalTime();
        return here.ToString(here.Date == AppClock.UtcNow.ToLocalTime().Date ? "t" : "g");
    }

    public static string Problem(CompanionProblem problem, bool pairing = false) => problem switch
    {
        CompanionProblem.Unreachable when pairing => MobileText.ProblemUnreachable,
        CompanionProblem.NotTheSame => MobileText.ProblemNotTheSame,
        CompanionProblem.BadCode    => MobileText.ProblemBadCode,
        CompanionProblem.Removed    => MobileText.ProblemRemoved,
        CompanionProblem.TooMany    => MobileText.ProblemTooMany,
        CompanionProblem.Gone       => MobileText.ProblemGone,
        _                           => MobileText.ProblemFailed,
    };
}

/// <summary>The first screen: connect to an EVE Console.</summary>
public sealed class WelcomeViewModel : Observable
{
    private readonly PhoneViewModel _app;

    public WelcomeViewModel(PhoneViewModel app)
    {
        _app  = app;
        Scan  = new(async () =>
        {
            Message = "";
            if (await _app.Phone.ScanAsync(MobileText.ScanPrompt) is { } text) await ConnectAsync(text);
        });
        Paste = new(async () => await ConnectAsync(ReadClipboard is null ? null : await ReadClipboard()));
        Type  = new(_app.ShowAddress);
    }

    public Tap Scan  { get; }
    public Tap Paste { get; }
    public Tap Type  { get; }

    /// <summary>Set by the view.</summary>
    public Func<Task<string?>>? ReadClipboard { get; set; }

    private string _message = "";
    public string Message { get => _message; set => Set(ref _message, value); }

    private bool _isConnecting;
    public bool IsConnecting { get => _isConnecting; private set => Set(ref _isConnecting, value); }

    private async Task ConnectAsync(string? text)
    {
        if (PairingLink.Read(text) is not { } link) { Message = MobileText.NotACode; return; }
        Message = "";
        IsConnecting = true;
        Message = await _app.PairAsync(link);
        IsConnecting = false;
    }
}

/// <summary>Without a camera: the PC's address typed, and a number to compare.</summary>
public sealed class AddressViewModel : Observable
{
    private readonly PhoneViewModel _app;
    private Action? _stop;

    public AddressViewModel(PhoneViewModel app)
    {
        _app    = app;
        Connect = new(ConnectAsync);
        Cancel  = new(() => _app.Back());
    }

    public Tap Connect { get; }
    public Tap Cancel  { get; }

    /// <summary>What an address looks like.</summary>
    public string Example { get; } = $"192.168.1.20:{CompanionApi.DefaultPort}";

    private string _address = "";
    public string Address { get => _address; set => Set(ref _address, value); }

    private string _number = "";
    /// <summary>To be the same on the PC, or "" before there is one.</summary>
    public string Number { get => _number; private set { if (Set(ref _number, value)) Changed(nameof(HasNumber)); } }
    public bool HasNumber => _number.Length > 0;

    private bool _isConnecting;
    public bool IsConnecting { get => _isConnecting; private set => Set(ref _isConnecting, value); }

    private string _message = "";
    public string Message { get => _message; private set => Set(ref _message, value); }

    /// <summary>Left: nobody waits for the PC any more.</summary>
    public void Stop() => _stop?.Invoke();

    private async Task ConnectAsync()
    {
        if (IsConnecting) return;
        Message = "";
        if (ComparePairing.AddressOf(Address) is not { } address) { Message = string.Format(MobileText.NotAnAddress, Example); return; }
        IsConnecting = true;
        using var stop = new CancellationTokenSource();
        _stop = stop.Cancel;
        var ct = stop.Token;
        var phone = _app.Phone;
        try
        {
            using var asked = await Task.Run(() => ComparePairing.StartAsync(address, phone.Key, phone.Name, phone.Platform, ct), ct);
            Number = asked.Number;
            var server = await Task.Run(() => asked.FinishAsync(ct), ct);
            if (!ct.IsCancellationRequested) _app.LetIn(server);
        }
        catch (OperationCanceledException) { /* NOSONAR - it was left */ }
        catch (CompanionException ex)
        {
            Message = ex.Problem != CompanionProblem.BadCode ? PhoneViewModel.Problem(ex.Problem, pairing: true) : HasNumber ? MobileText.NotLetIn : MobileText.NotOffered;
        }
        _stop = null;
        (Number, IsConnecting) = ("", false);
    }
}

/// <summary>Asks before a link from outside the app connects it to anything.</summary>
public sealed class ConfirmViewModel : Observable
{
    public ConfirmViewModel(PhoneViewModel app, PairingLink link)
    {
        Text     = string.Format(MobileText.ConfirmText, string.Join(", ", link.Addresses));
        Replaces = app.Client is { } now ? string.Format(MobileText.ConfirmReplaces, now.Server.Info.Name) : "";
        Yes = new(async () =>
        {
            Message = "";
            IsConnecting = true;
            Message = await app.PairAsync(link);
            IsConnecting = false;
        });
        No = new(() => { app.Back(); });
    }

    public string Text     { get; }
    public string Replaces { get; }
    public Tap Yes { get; }
    public Tap No  { get; }

    private string _message = "";
    public string Message { get => _message; private set => Set(ref _message, value); }

    private bool _isConnecting;
    public bool IsConnecting { get => _isConnecting; private set => Set(ref _isConnecting, value); }
}

/// <summary>The EVE Console this phone belongs to, and the way out.</summary>
public sealed class ConnectionViewModel : Observable, IShown
{
    public ConnectionViewModel(PhoneViewModel app)
    {
        var info  = app.Client?.Server.Info;
        Name      = info?.Name ?? "";
        Version   = info?.Version ?? "";
        Back      = new(() => { app.Back(); });
        Leave     = new(async () =>
        {
            if (!IsAsking) { IsAsking = true; return; }
            await app.LeaveAsync();
        });
        Stay      = new(() => IsAsking = false);
        HideWatching = new(app.Phone.OpenWatching);
        _app      = app;
        _look     = new(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => _ = LookAsync()) { IsEnabled = false };
        _wishes   = app.Store.Wishes() ?? new();
        _isLockOn = app.Store.Lock;
        Licences  = new(() => app.Push(new LicencesViewModel(app)));
    }

    public Tap Licences { get; }
    public AppUpdates Updates => _app.Updates;
    /// <summary>The phone app's own, which is updated apart from the PC's.</summary>
    public string AppVersion { get; } = typeof(PhoneApp).Assembly.GetName().Version?.ToString(3) ?? "";

    // ── The lock ──

    public bool CanLock => _app.Phone.CanLock;

    private bool _isLockOn;
    public bool IsLockOn
    {
        get => _isLockOn;
        set { if (Set(ref _isLockOn, value)) _ = LockAsync(value); }
    }

    /// <summary>Asked for once as it is turned on, so that nobody is locked out by a lock that does not open; and as it is turned off.</summary>
    private async Task LockAsync(bool on)
    {
        if (await _app.Phone.UnlockAsync(MobileText.UnlockTitle)) { _app.Store.Lock = on; return; }
        _isLockOn = _app.Store.Lock;
        Changed(nameof(IsLockOn));
    }

    // ── Notifications ──

    private readonly PhoneViewModel _app;
    private NotifyWishes _wishes;

    public bool Alarms   { get => _wishes.Alarms;   set { if (value != _wishes.Alarms)   Wish(_wishes with { Alarms = value }); } }
    public bool AllAlarms { get => _wishes.AllAlarms; set { if (value != _wishes.AllAlarms) Wish(_wishes with { AllAlarms = value }); } }
    /// <summary>With every alarm wanted there is no choosing among them.</summary>
    public bool CanChooseAlarms => !_wishes.AllAlarms;
    public bool Alerts   { get => _wishes.Alerts;   set { if (value != _wishes.Alerts)   Wish(_wishes with { Alerts = value }); } }
    public bool Messages { get => _wishes.Messages; set { if (value != _wishes.Messages) Wish(_wishes with { Messages = value }); } }

    private string _refused = "";
    /// <summary>Why there are none although they are wanted, or "".</summary>
    public string Refused { get => _refused; private set => Set(ref _refused, value); }

    private void Wish(NotifyWishes wishes)
    {
        var first = !_wishes.Any;
        _wishes = wishes;
        if (first) _app.Store.ForgetPlace();
        _app.Store.Keep(wishes);
        ShowWishes();
        Refused = "";
        if (wishes.Any) _ = AllowAsync();
        else _app.Phone.Watch(false);
    }

    private void ShowWishes()
    {
        foreach (var name in new[] { nameof(Alarms), nameof(AllAlarms), nameof(CanChooseAlarms), nameof(Alerts), nameof(Messages), nameof(CanHideWatching) }) Changed(name);
    }

    /// <summary>The phone's own notification that the connection is kept is there, and can be hidden.</summary>
    public bool CanHideWatching => _wishes.Any && _app.Phone.ShowsWatching;
    public Tap  HideWatching    { get; }

    private async Task AllowAsync()
    {
        var may = _app.Phone.CanNotify || await _app.Phone.AllowNotifyAsync();
        if (!_wishes.Any) return;
        if (may)
        {
            _app.Phone.Watch(true);
            Changed(nameof(CanHideWatching));
            return;
        }
        // Off again, or the switch would say what is not so.
        _wishes = new();
        _app.Store.Keep(_wishes);
        ShowWishes();
        Refused = MobileText.NotifyRefused;
    }

    public string Name      { get; }
    public string Version   { get; }
    public string Addresses => string.Join("\n", _app.Client?.Server.Info.Addresses ?? []);

    // ── The way there ──

    /// <summary>How it is reached now, and how it would be from somewhere else.</summary>
    public string Way  => _isLost ? string.Format(MobileText.CannotReach, Name) : _app.Client is { IsAway: true, Server.Info.Away: { } away } ? string.Format(MobileText.WayThrough, new Uri(away.Address).Authority) : MobileText.WayDirect;
    public string Away => _app.Client?.Server.Info.Away is { } away ? string.Format(MobileText.WayThrough, new Uri(away.Address).Authority) : MobileText.AwayOff;

    private CompanionClient? _shown;
    public void InFront(bool yes)
    {
        if (_shown is { } was) { was.WayChanged -= Moved; was.ServerChanged -= Told; }
        _shown = yes ? _app.Client : null;
        _look.IsEnabled = _shown is not null;
        // Back from the phone's own settings, it may be hidden by now.
        if (yes) Changed(nameof(CanHideWatching));
        if (_shown is not { } now) return;
        now.WayChanged    += Moved;
        now.ServerChanged += Told;
        ShowWay();
        _ = LookAsync();
    }

    /// <summary>While it is looked at: whoever walks out of the house with it in hand sees it change over.</summary>
    private readonly DispatcherTimer _look;
    private bool _isLost, _isLooking;
    private async Task LookAsync()
    {
        if (_isLooking || _shown is not { } client) return;
        _isLooking = true;
        var isThere = await Task.Run(() => client.LookAsync());
        _isLooking = false;
        if (client != _shown) return;
        _isLost = !isThere;
        ShowWay();
    }
    private void Moved() => OnUi.Post(ShowWay);
    private void Told(PairedServer server) => Moved();
    private void ShowWay() { foreach (var name in new[] { nameof(Way), nameof(Away), nameof(Addresses) }) Changed(name); }

    public Tap Back  { get; }
    /// <summary>The first tap says what it does; the second does it.</summary>
    public Tap Leave { get; }
    public Tap Stay  { get; }

    private bool _isAsking;
    public bool IsAsking { get => _isAsking; private set => Set(ref _isAsking, value); }
}
