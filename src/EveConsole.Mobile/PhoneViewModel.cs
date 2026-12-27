using System.Globalization;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;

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
        if (_store.Server() is { } server) Connect(server);
        else { Speak(_phoneLanguage); _screen = new WelcomeViewModel(this); }
    }

    private object? _screen;
    public object? Screen { get => _screen; private set => Set(ref _screen, value); }

    /// <summary>The interface is in another language now: what is on screen has to be made anew.</summary>
    public event Action? LanguageChanged;

    public CompanionClient? Client => _client;
    public PhoneStore Store => _store;
    public IPhone Phone => _phone;

    public void Dispose() => _client?.Dispose();

    // ── Going about ──────────────────────────────────────────────────────────

    /// <summary>The phone's back button. False when there is nothing to go back to, and the app closes.</summary>
    public bool Back()
    {
        switch (Screen)
        {
            case ConnectionViewModel:                          ShowHome(); return true;
            case ConfirmViewModel when _client is not null:    ShowHome(); return true;
            case ConfirmViewModel:                             Screen = new WelcomeViewModel(this); return true;
            default:                                           return false;
        }
    }

    private OverviewViewModel? _home;
    public void ShowHome() => Screen = _home ??= new OverviewViewModel(this);
    public void ShowConnection() => Screen = new ConnectionViewModel(this);

    /// <summary>The app came to the front, or went behind another. It asks nothing while nobody looks.</summary>
    public void InFront(bool yes) => _home?.InFront(yes);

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

        _store.Forget();
        _store.Keep(server);
        Connect(server);
        return "";
    }

    private void Connect(PairedServer server)
    {
        _client?.Dispose();
        _home?.InFront(false);
        _home = null;
        _client = new CompanionClient(server, _phone.Key);
        _client.ServerChanged += to => OnUi.Post(() =>
        {
            _store.Keep(to);
            if (Speak(LanguageOf(to))) LanguageChanged?.Invoke();
        });
        var other = Speak(LanguageOf(server));
        ShowHome();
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
        _home?.InFront(false);
        _home = null;
        _client?.Dispose();
        _client = null;
        var other = Speak(_phoneLanguage);
        Screen = new WelcomeViewModel(this) { Message = say };
        if (other) LanguageChanged?.Invoke();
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

    public static string Problem(CompanionProblem problem, bool pairing = false) => problem switch
    {
        CompanionProblem.Unreachable when pairing => MobileText.ProblemUnreachable,
        CompanionProblem.NotTheSame => MobileText.ProblemNotTheSame,
        CompanionProblem.BadCode    => MobileText.ProblemBadCode,
        CompanionProblem.Removed    => MobileText.ProblemRemoved,
        CompanionProblem.TooMany    => MobileText.ProblemTooMany,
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
    }

    public Tap Scan  { get; }
    public Tap Paste { get; }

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
public sealed class ConnectionViewModel : Observable
{
    public ConnectionViewModel(PhoneViewModel app)
    {
        var info  = app.Client?.Server.Info;
        Name      = info?.Name ?? "";
        Version   = info?.Version ?? "";
        Addresses = string.Join("\n", info?.Addresses ?? []);
        Back      = new(() => { app.Back(); });
        Leave     = new(async () =>
        {
            if (!IsAsking) { IsAsking = true; return; }
            await app.LeaveAsync();
        });
        Stay      = new(() => IsAsking = false);
    }

    public string Name      { get; }
    public string Version   { get; }
    public string Addresses { get; }
    public Tap Back  { get; }
    /// <summary>The first tap says what it does; the second does it.</summary>
    public Tap Leave { get; }
    public Tap Stay  { get; }

    private bool _isAsking;
    public bool IsAsking { get => _isAsking; private set => Set(ref _isAsking, value); }
}
