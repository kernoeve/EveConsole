using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Mobile;

/// <summary>What needs doing, and how the last day, week or month went.</summary>
public sealed class OverviewViewModel : Observable
{
    private static readonly TimeSpan AskEvery = TimeSpan.FromMinutes(1);

    private readonly PhoneViewModel _app;
    private readonly DispatcherTimer _timer;
    private OverviewReply? _shown;
    private int _asked;

    public OverviewViewModel(PhoneViewModel app)
    {
        _app = app;
        Periods =
        [
            new(24, MobileText.Last24Hours, this), new(24 * 7, MobileText.Last7Days, this), new(24 * 30, MobileText.Last30Days, this),
        ];
        _period = Periods[0];
        _period.IsChosen = true;
        Refresh    = new(RefreshAsync);
        Connection = new(app.ShowConnection);
        StartOver  = new(() => app.Forget(""));
        _timer = new(AskEvery, DispatcherPriority.Background, (_, _) => _ = RefreshAsync());
        if (app.Store.Overview(_period.Hours) is { } kept) Show(kept);
        InFront(true);
    }

    public string PcName => _app.Client?.Server.Info.Name ?? "";
    public Tap Refresh    { get; }
    public Tap Connection { get; }
    public Tap StartOver  { get; }

    public void InFront(bool yes)
    {
        _timer.IsEnabled = yes;
        if (yes) _ = RefreshAsync();
    }

    // ── The period ───────────────────────────────────────────────────────────

    public IReadOnlyList<PeriodVm> Periods { get; }
    private PeriodVm _period;

    internal Task ChooseAsync(PeriodVm period)
    {
        if (period == _period) return Task.CompletedTask;
        _period.IsChosen = false;
        _period = period;
        _period.IsChosen = true;
        if (_app.Store.Overview(period.Hours) is { } kept) Show(kept);
        return RefreshAsync();
    }

    // ── What it shows ────────────────────────────────────────────────────────

    public ObservableCollection<AlertVm> Alerts { get; } = [];
    public bool HasAlerts => Alerts.Count > 0;
    public bool NoAlerts  => _shown is { HasCharacters: true } && Alerts.Count == 0;
    public bool HasFigures => _shown is { HasCharacters: true };
    public bool NoCharacters => _shown is { HasCharacters: false };

    public IReadOnlyList<FigureVm> InPeriod { get; private set; } = [];
    public IReadOnlyList<FigureVm> Now      { get; private set; } = [];

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private string _warning = "";
    /// <summary>What is in the way of anything newer. ⚠️ What is on screen stays there, and says how old it is.</summary>
    public string Warning { get => _warning; private set => Set(ref _warning, value); }

    private bool _isRemoved;
    public bool IsRemoved { get => _isRemoved; private set => Set(ref _isRemoved, value); }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    public async Task RefreshAsync()
    {
        if (_app.Client is not { } client || IsRemoved) return;
        var mine  = ++_asked;
        var hours = _period.Hours;
        IsLoading = true;
        try
        {
            var reply = await Task.Run(() => client.OverviewAsync(hours));
            if (mine != _asked) return;   // another period was chosen since
            _app.Store.Keep(reply);
            Warning = "";
            Show(reply);
        }
        catch (CompanionException ex)
        {
            if (mine != _asked) return;
            IsRemoved = ex.Problem == CompanionProblem.Removed;
            Warning = ex.Problem != CompanionProblem.Unreachable ? PhoneViewModel.Problem(ex.Problem) : string.Format(MobileText.CannotReach, PcName);
        }
        catch (ObjectDisposedException) { /* NOSONAR - the phone was disconnected while it was asking */ }
        finally { if (mine == _asked) IsLoading = false; }
    }

    private void Show(OverviewReply reply)
    {
        _shown = reply;
        Status = string.Format(MobileText.UpdatedAt, When(reply.At));
        Alerts.Clear();
        foreach (var alert in reply.Alerts) Alerts.Add(new(alert, this));
        var a = reply.Activity;
        InPeriod =
        [
            new(MobileText.Sales, IskText.Short(a.Sold), a.Sales),
            new(MobileText.Purchases, IskText.Short(a.Bought), a.Purchases),
            new(MobileText.JobsDelivered, a.JobsDelivered),
            new(MobileText.Kills, a.Kills),
            new(MobileText.Losses, a.Losses),
        ];
        Now =
        [
            new(MobileText.SellOrders, IskText.Short(a.SellOrdersIsk), a.SellOrders),
            new(MobileText.BuyOrders, IskText.Short(a.BuyOrdersIsk), a.BuyOrders),
            new(MobileText.JobsRunning, a.JobsRunning),
            new(MobileText.Contracts, a.Contracts),
        ];
        Changed(nameof(InPeriod));
        Changed(nameof(Now));
        Changed(nameof(HasFigures));
        Changed(nameof(NoCharacters));
        Changed(nameof(PcName));
        AlertsChanged();
    }

    /// <summary>The time for today, the date with it for anything older: this may be from last week.</summary>
    private static string When(DateTimeOffset at)
    {
        var here = at.ToLocalTime();
        return here.ToString(here.Date == AppClock.UtcNow.ToLocalTime().Date ? "t" : "g");
    }

    private void AlertsChanged()
    {
        Changed(nameof(HasAlerts));
        Changed(nameof(NoAlerts));
    }

    internal async Task DismissAsync(AlertVm alert)
    {
        if (_app.Client is not { } client || alert.Item.DismissKey is not { } key) return;
        try { await Task.Run(() => client.DismissAlertAsync(key)); }
        catch (CompanionException ex)
        {
            Warning = ex.Problem != CompanionProblem.Unreachable ? PhoneViewModel.Problem(ex.Problem) : string.Format(MobileText.CannotReach, PcName);
            return;
        }
        // What is being loaded may still have it in: that answer is not waited for.
        _asked++;
        IsLoading = false;
        Alerts.Remove(alert);
        if (_shown is { } shown) _app.Store.Keep(_shown = shown with { Alerts = [.. shown.Alerts.Where(a => a.DismissKey != key)] });
        AlertsChanged();
    }
}

public sealed class PeriodVm : Observable
{
    public PeriodVm(int hours, string name, OverviewViewModel overview)
    {
        Hours  = hours;
        Name   = name;
        Choose = new(() => overview.ChooseAsync(this));
    }

    public int    Hours { get; }
    public string Name  { get; }
    public Tap    Choose { get; }

    private bool _isChosen;
    public bool IsChosen { get => _isChosen; set => Set(ref _isChosen, value); }
}

public sealed class AlertVm : Observable
{
    public AlertVm(AlertItem item, OverviewViewModel overview)
    {
        Item    = item;
        Dismiss = new(() => overview.DismissAsync(this));
        if (item.CharacterId > 0) _ = LoadAsync(item.CharacterId);
    }

    public AlertItem Item { get; }
    public string Message => Item.Message;
    public bool CanDismiss => Item.DismissKey is not null;
    public Tap Dismiss { get; }

    private Bitmap? _portrait;
    public Bitmap? Portrait { get => _portrait; private set { if (Set(ref _portrait, value)) Changed(nameof(HasPortrait)); } }
    public bool HasPortrait => _portrait is not null;

    private async Task LoadAsync(long character) => Portrait = await Portraits.OfAsync(character);
}

/// <summary>One number under its name, with how many it is made of where it is an amount.</summary>
public sealed class FigureVm(string name, string value, string count = "")
{
    public FigureVm(string name, int count) : this(name, count.ToString("N0")) { }
    public FigureVm(string name, string isk, int count) : this(name, isk, count.ToString("N0")) { }

    public string Name     => name;
    public string Value    => value;
    public string Count    => count;
    public bool   HasCount => count.Length > 0;
}
