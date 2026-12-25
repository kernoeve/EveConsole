using Avalonia.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reactive;
using System.Reactive.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Pi;
using EveConsole.Services.Worklist;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using SkiaSharp;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public record ActivityPeriodOption(string Label, int Hours)
{
    public override string ToString() => Label;
}

public partial class NewsItemVm : ReactiveObject
{
    public string Title       { get; }
    public string Link        { get; }
    public string PubDateText { get; }
    public string PreviewText { get; }
    public string FullText    { get; }
    public bool   HasBody     { get; }
    public bool   CanExpand   { get; }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(IsCollapsed));
            this.RaisePropertyChanged(nameof(ExpandLabel));
        }
    }
    public bool   IsCollapsed => !IsExpanded;
    public string ExpandLabel => IsExpanded ? OverviewText.NewsLess : OverviewText.NewsMore;

    public ReactiveCommand<Unit, Unit> ToggleCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenCommand   { get; }

    public NewsItemVm(NewsItem item)
    {
        Title       = item.Title;
        Link        = item.Link;
        PubDateText = item.PubDateText;

        FullText    = HtmlToText(item.DescriptionHtml);
        HasBody     = FullText.Length > 0;
        PreviewText = MakePreview(FullText, maxChars: 300);
        CanExpand   = HasBody && FullText.Length > PreviewText.Length;

        ToggleCommand = ReactiveCommand.Create(() => { IsExpanded = !IsExpanded; });
        // A news item's link is the feed's, not ours: confirmed like any other content link.
        OpenCommand   = ReactiveCommand.Create(() => ExternalLinks.Open(Link));
    }

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";

        // Headers → upper-case line
        html = HtmlHeading.Replace(html,
            m => "\n" + WebUtility.HtmlDecode(HtmlTag.Replace(m.Groups[1].Value, "")).ToUpperInvariant() + "\n");

        // Horizontal rules → divider
        html = HtmlRule.Replace(html, "\n──────────────\n");

        // Block tags → newlines
        html = HtmlBlockOpen.Replace(html, "\n");
        html = HtmlBlockClose.Replace(html, "\n");
        html = HtmlBreak.Replace(html, "\n");

        // Keep link text, discard tag
        html = HtmlAnchor.Replace(html, "$1");

        // Strip all remaining tags
        html = HtmlTag.Replace(html, "");

        // Decode HTML entities (&#39; → ', &nbsp; → space, etc.)
        html = WebUtility.HtmlDecode(html);

        // Normalise whitespace
        html = Blanks.Replace(html, " ");
        html = IndentAfterBreak.Replace(html, "\n");
        html = ManyBreaks.Replace(html, "\n\n");

        return html.Trim();
    }

    [GeneratedRegex(@"<h[1-6][^>]*>(.*?)</h[1-6]>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlHeading { get; }
    [GeneratedRegex(@"<hr\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlRule { get; }
    [GeneratedRegex(@"<(p|div|li|tr)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockOpen { get; }
    [GeneratedRegex(@"</(p|div|ul|ol)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockClose { get; }
    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBreak { get; }
    [GeneratedRegex(@"<a[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlAnchor { get; }
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTag { get; }
    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Blanks { get; }
    [GeneratedRegex(@"\n[ \t]+")]
    private static partial Regex IndentAfterBreak { get; }
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBreaks { get; }

    private static string MakePreview(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return text;

        // Prefer breaking at a paragraph boundary
        var paraEnd = text.IndexOf("\n\n", StringComparison.Ordinal);
        if (paraEnd > 30 && paraEnd <= maxChars) return text[..paraEnd] + "…";

        // Fall back to the last sentence end before maxChars
        var sentEnd = text.LastIndexOf(". ", maxChars, StringComparison.Ordinal);
        if (sentEnd > 30) return text[..(sentEnd + 1)] + "…";

        return text[..maxChars].TrimEnd() + "…";
    }

}

public class AlertRowVm : ReactiveObject
{
    public string Message       { get; init; } = "";
    public bool   IsDismissible { get; init; } = false;

    /// <summary>Names what a dismissal removes, so a refresh that began before the click does not bring it back.</summary>
    public string? DismissKey    { get; init; }


    public ReactiveCommand<Unit, Unit>? DismissCommand { get; init; }

    public ReactiveCommand<Unit, Unit>? NavigateCommand { get; init; }
    public bool IsClickable => NavigateCommand is not null;

    // Alert-specific leading icon. When set (e.g. a character portrait for skill-queue
    // alerts) it replaces the default warning glyph.
    public Bitmap? Icon { get; init; }
    public bool HasIcon => Icon is not null;
    public bool NoIcon  => Icon is null;
}

/// <summary>
/// A notification on the Overview: its icon, what it is and how long ago, and a line or three of
/// what matters for its type (<see cref="NotificationBrief"/>) — a bill's kind, where, how much
/// and when due; a standing's who, by how much and for whom. The rest is a click away: the card
/// opens the notification in the Notifications tool.
/// </summary>
public class NotificationBoxVm : ReactiveObject
{
    public long   NotificationId { get; init; }
    public string Title          { get; init; } = "";
    public string AgeText        { get; init; } = "";
    public bool   IsUnread       { get; init; }
    public string UnreadDot      => IsUnread ? "●" : "";
    public IReadOnlyList<NotifBriefLineVm> Lines { get; init; } = [];

    /// <summary>The leading icon's images.evetech.net path — the structure, the character a
    /// membership notice is about, the sender — or null for the glyph.</summary>
    public string? IconPath      { get; init; }
    public string  FallbackGlyph { get; init; } = "✉";

    /// <summary>Fetched the first time the card is shown: the list is virtualised, and most of
    /// a busy month's cards are never scrolled to.</summary>
    public Bitmap? Icon
    {
        get
        {
            if (!_iconRequested && IconPath is not null) { _iconRequested = true; _ = LoadIconAsync(); }
            return _icon;
        }
    }
    private Bitmap? _icon;
    private bool    _iconRequested;

    public bool HasIcon => Icon is not null;
    public bool NoIcon  => !HasIcon;

    private async Task LoadIconAsync()
    {
        var bmp = await EveImageCache.GetAsync($"https://images.evetech.net/{IconPath}");
        if (bmp is null) return;
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            _icon = bmp;
            this.RaisePropertyChanged(nameof(Icon));
            this.RaisePropertyChanged(nameof(HasIcon));
            this.RaisePropertyChanged(nameof(NoIcon));
        });
    }

    public void Open() => EntityNavigator.Instance.Notification(NotificationId);
}

public sealed class OverviewViewModel : ReactiveObject, IDisposable
{
    private readonly AppDbContext           _db;
    private readonly AlertSettingsViewModel _alertSettings;
    private readonly AppErrorLogger         _errorLogger;
    private readonly NewsService            _newsService;
    private readonly IDbContextFactory<AppDbContext>? _dbFactory;
    private readonly ContractNameResolver?  _names;

    // ── Period selection ──────────────────────────────────────────────────────
    public IReadOnlyList<ActivityPeriodOption> Periods { get; } =
    [
        new(OverviewText.PeriodLast24Hours,  24),
        new(OverviewText.PeriodLast7Days,    168),
        new(OverviewText.PeriodLast30Days,   720),
        new(OverviewText.PeriodLast90Days,   2160),
    ];

    private ActivityPeriodOption _selectedPeriod;
    public ActivityPeriodOption SelectedPeriod
    {
        get => _selectedPeriod;
        set => this.RaiseAndSetIfChanged(ref _selectedPeriod, value);
    }

    // ── Period metrics (grid) ─────────────────────────────────────────────────
    private string _mktSellCount      = "—"; public string MktSellCount      { get => _mktSellCount;      set => this.RaiseAndSetIfChanged(ref _mktSellCount,      value); }
    private string _mktSellIsk        = "—"; public string MktSellIsk        { get => _mktSellIsk;        set => this.RaiseAndSetIfChanged(ref _mktSellIsk,        value); }
    private string _mktBuyCount       = "—"; public string MktBuyCount       { get => _mktBuyCount;       set => this.RaiseAndSetIfChanged(ref _mktBuyCount,       value); }
    private string _mktBuyIsk         = "—"; public string MktBuyIsk         { get => _mktBuyIsk;         set => this.RaiseAndSetIfChanged(ref _mktBuyIsk,         value); }
    private string _completedJobCount = "—"; public string CompletedJobCount { get => _completedJobCount; set => this.RaiseAndSetIfChanged(ref _completedJobCount, value); }
    private string _shipKillCount     = "—"; public string ShipKillCount     { get => _shipKillCount;     set => this.RaiseAndSetIfChanged(ref _shipKillCount,     value); }
    private string _shipLossCount     = "—"; public string ShipLossCount     { get => _shipLossCount;     set => this.RaiseAndSetIfChanged(ref _shipLossCount,     value); }

    // ── Period income / expense totals ────────────────────────────────────────
    private string _incomeTotalText  = ""; public string IncomeTotalText  { get => _incomeTotalText;  private set => this.RaiseAndSetIfChanged(ref _incomeTotalText,  value); }
    private string _expenseTotalText = ""; public string ExpenseTotalText { get => _expenseTotalText; private set => this.RaiseAndSetIfChanged(ref _expenseTotalText, value); }

    // ── Current-state metrics (grid) ──────────────────────────────────────────
    private string _sellOrderCount = "—"; public string SellOrderCount { get => _sellOrderCount; set => this.RaiseAndSetIfChanged(ref _sellOrderCount, value); }
    private string _sellOrderIsk   = "—"; public string SellOrderIsk   { get => _sellOrderIsk;   set => this.RaiseAndSetIfChanged(ref _sellOrderIsk,   value); }
    private string _buyOrderCount  = "—"; public string BuyOrderCount  { get => _buyOrderCount;  set => this.RaiseAndSetIfChanged(ref _buyOrderCount,  value); }
    private string _buyOrderIsk    = "—"; public string BuyOrderIsk    { get => _buyOrderIsk;    set => this.RaiseAndSetIfChanged(ref _buyOrderIsk,    value); }
    private string _ctrActiveCount = "—"; public string CtrActiveCount { get => _ctrActiveCount; set => this.RaiseAndSetIfChanged(ref _ctrActiveCount, value); }
    private string _activeJobCount = "—"; public string ActiveJobCount { get => _activeJobCount; set => this.RaiseAndSetIfChanged(ref _activeJobCount, value); }

    // ── Status ────────────────────────────────────────────────────────────────
    private string _loadStatus = "";
    public string LoadStatus
    {
        get => _loadStatus;
        private set => SetLoadStatus(value, failed: false);
    }

    /// <summary>The status is the error a load ended in. A flag of its own rather than a test of
    /// the text: the status is in the interface language, and "Error:" is only its English.</summary>
    public bool HasLoadError  { get; private set; }
    public bool HasLoadStatus => LoadStatus.Length > 0;

    private void SetLoadStatus(string text, bool failed)
    {
        HasLoadError = failed;
        this.RaiseAndSetIfChanged(ref _loadStatus, text, nameof(LoadStatus));
        this.RaisePropertyChanged(nameof(HasLoadStatus));
        this.RaisePropertyChanged(nameof(HasLoadError));
    }

    // ── Pie charts ────────────────────────────────────────────────────────────
    private ISeries[] _incomeSeries = [];
    public ISeries[] IncomeSeries  { get => _incomeSeries;  private set => this.RaiseAndSetIfChanged(ref _incomeSeries,  value); }

    private ISeries[] _expenseSeries = [];
    public ISeries[] ExpenseSeries { get => _expenseSeries; private set => this.RaiseAndSetIfChanged(ref _expenseSeries, value); }

    private bool _hasIncomeData;
    public bool HasIncomeData  { get => _hasIncomeData;  private set => this.RaiseAndSetIfChanged(ref _hasIncomeData,  value); }

    private bool _hasExpenseData;
    public bool HasExpenseData { get => _hasExpenseData; private set => this.RaiseAndSetIfChanged(ref _hasExpenseData, value); }

    // ── Alerts ────────────────────────────────────────────────────────────────
    public ObservableCollection<AlertRowVm> Alerts { get; } = [];

    private bool _hasAlerts;
    public bool HasAlerts { get => _hasAlerts; private set => this.RaiseAndSetIfChanged(ref _hasAlerts, value); }
    public bool NoAlerts  => !HasAlerts;

    // EVE image-server images (portraits, corp/alliance logos, type icons) used as alert
    // and notification icons, cached by path across polls so each is fetched at most once.
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    // Concurrent because notification detail fills four boxes at once, each fetching an icon.
    // As a plain Dictionary, two simultaneous inserts corrupted it — and a torn dictionary stays
    // broken for the life of the view model, losing entries silently long after the exception.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Bitmap> _imageCache = new();

    // path is relative to https://images.evetech.net/ (e.g. "characters/123/portrait?size=64").
    private async Task<Bitmap?> GetImageAsync(string path)
    {
        if (_imageCache.TryGetValue(path, out var cached))
            return cached;
        try
        {
            var bytes = await _http.GetByteArrayAsync($"https://images.evetech.net/{path}");
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            _imageCache[path] = bmp;
            return bmp;
        }
        catch { return null; }   // icon is optional; retry on the next poll
    }

    private Task<Bitmap?> GetPortraitAsync(long characterId) =>
        GetImageAsync($"characters/{characterId}/portrait?size=64");

    // ── News feed ─────────────────────────────────────────────────────────────
    public ObservableCollection<NewsItemVm> NewsItems { get; } = [];

    private bool _hasNews;
    public bool HasNews { get => _hasNews; private set => this.RaiseAndSetIfChanged(ref _hasNews, value); }
    public bool NoNews  => !HasNews;

    // ── Recent notifications ────────────────────────────────────────────────────
    // Replaced whole on each load: a bound collection filled a card at a time makes the list
    // react once per card, and a busy period runs to a thousand of them.
    private IReadOnlyList<NotificationBoxVm> _recentNotifications = [];
    public IReadOnlyList<NotificationBoxVm> RecentNotifications
    {
        get => _recentNotifications;
        private set => this.RaiseAndSetIfChanged(ref _recentNotifications, value);
    }

    private bool _hasNotifications;
    public bool HasNotifications { get => _hasNotifications; private set => this.RaiseAndSetIfChanged(ref _hasNotifications, value); }
    public bool NoNotifications  => !HasNotifications;

    // ── Personal killmails section ──────────────────────────────────────────────
    public ObservableCollection<Activity24hKillRowVm> PersonalKills { get; } = [];

    private bool _hasPersonalKills;
    public bool HasPersonalKills { get => _hasPersonalKills; private set => this.RaiseAndSetIfChanged(ref _hasPersonalKills, value); }
    public bool NoPersonalKills  => !HasPersonalKills;

    private string _personalKillCount = "—"; public string PersonalKillCount { get => _personalKillCount; private set => this.RaiseAndSetIfChanged(ref _personalKillCount, value); }
    private string _personalKillIsk   = "—"; public string PersonalKillIsk   { get => _personalKillIsk;   private set => this.RaiseAndSetIfChanged(ref _personalKillIsk,   value); }
    private string _personalLossCount = "—"; public string PersonalLossCount { get => _personalLossCount; private set => this.RaiseAndSetIfChanged(ref _personalLossCount, value); }
    private string _personalLossIsk   = "—"; public string PersonalLossIsk   { get => _personalLossIsk;   private set => this.RaiseAndSetIfChanged(ref _personalLossIsk,   value); }

    private HashSet<int> _lastPersonalKillIds = [];

    // ── Standing projects section ───────────────────────────────────────────────
    public ObservableCollection<StandingProjectRowVm> StandingProjects { get; } = [];
    private bool _hasStandingProjects;
    public bool HasStandingProjects { get => _hasStandingProjects; private set => this.RaiseAndSetIfChanged(ref _hasStandingProjects, value); }
    public bool NoStandingProjects  => !HasStandingProjects;

    public ObservableCollection<StandingBuyOrderRowVm> StandingBuyOrders { get; } = [];
    private bool _hasStandingBuyOrders;
    public bool HasStandingBuyOrders { get => _hasStandingBuyOrders; private set => this.RaiseAndSetIfChanged(ref _hasStandingBuyOrders, value); }
    public bool NoStandingBuyOrders  => !HasStandingBuyOrders;

    // Orders — every outstanding order, across all stores and the hand-entered ones.
    public ObservableCollection<OrderSummaryRowVm> Orders { get; } = [];
    private bool _hasOrders;
    public bool HasOrders { get => _hasOrders; private set => this.RaiseAndSetIfChanged(ref _hasOrders, value); }
    public bool NoOrders  => !HasOrders;

    // ── Loading state ─────────────────────────────────────────────────────────
    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    // Local: the period this screen is showing is a view choice, not a shared setting.
    private readonly CorpActivityService?     _corpActivity;
    private readonly StandingBuyOrderService?  _standingBuyOrders;
    private readonly IndyFacilityCheckService? _indyFacilityCheck;

    // Wired by MainWindowViewModel after construction — lets alert rows jump to the
    // relevant UI (character skills tab, corp activity standing projects tab).
    public Action<string>? NavigateToCharacterSkills               { get; set; }
    public Action?          NavigateToStandingProjects              { get; set; }
    public Action?          NavigateToStandingBuyOrders             { get; set; }
    public Action?          NavigateToIndustryJobs                  { get; set; }
    /// <summary>The Contracts tool on every character and personal corporation, active only, soonest to expire first.</summary>
    public Action?          NavigateToActiveContracts               { get; set; }
    public Action?          NavigateToEveMail                       { get; set; }
    public Action?          NavigateToGroupChat                     { get; set; }
    public Action?          NavigateToMessages                      { get; set; }
    public Action?          NavigateToOrderTracker                  { get; set; }
    public Action<int>?     RequestOpenKillmail                     { get; set; }
    public Action<string>?  OpenToolRequested                       { get; set; }  // open a tool by id
    /// <summary>The Planetary Industry tool on one colony (character, planet), or on its list when
    /// both are null; the second opens its Characters tab.</summary>
    public Action<long?, int?>? NavigateToPi                        { get; set; }
    public Action?          NavigateToPiCharacters                  { get; set; }
    /// <summary>Corp Structures on a corporation, with one structure chosen when not null.</summary>
    public Action<long, long?>? NavigateToCorpStructures            { get; set; }
    /// <summary>Opens Mercenary Dens, on the den given.</summary>
    public Action<long?>? NavigateToMercenaryDens                   { get; set; }

    /// <summary>Planetary Industry colonies, for the PI alerts. Set by MainWindowViewModel; null
    /// leaves them out.</summary>
    public PiService?       Pi                                      { get; set; }
    public Action?          OpenAlertSettingsRequested              { get; set; }  // Settings ▸ Alerts

    /// <summary>
    /// An Overview that isn't the main window's goes where the main one goes and embeds the same
    /// tools, so it takes all of that from the main one rather than being wired up a second time.
    /// <para>⚠️ Anything wired onto the Overview after construction belongs here too.</para>
    /// </summary>
    public void WireLike(OverviewViewModel main)
    {
        NavigateToCharacterSkills   = main.NavigateToCharacterSkills;
        NavigateToStandingProjects  = main.NavigateToStandingProjects;
        NavigateToStandingBuyOrders = main.NavigateToStandingBuyOrders;
        NavigateToIndustryJobs      = main.NavigateToIndustryJobs;
        NavigateToActiveContracts   = main.NavigateToActiveContracts;
        NavigateToEveMail           = main.NavigateToEveMail;
        NavigateToGroupChat         = main.NavigateToGroupChat;
        NavigateToMessages          = main.NavigateToMessages;
        NavigateToOrderTracker      = main.NavigateToOrderTracker;
        RequestOpenKillmail         = main.RequestOpenKillmail;
        OpenToolRequested           = main.OpenToolRequested;
        NavigateToPi                = main.NavigateToPi;
        NavigateToPiCharacters      = main.NavigateToPiCharacters;
        NavigateToCorpStructures    = main.NavigateToCorpStructures;
        NavigateToMercenaryDens     = main.NavigateToMercenaryDens;
        Pi                          = main.Pi;
        OpenAlertSettingsRequested  = main.OpenAlertSettingsRequested;
        SaleListingBuild            = main.SaleListingBuild;
        SaleListingMarket           = main.SaleListingMarket;
        IncomeExpense               = main.IncomeExpense;
        Worklist                    = main.Worklist;
    }

    // Shared Sale Listing tool VMs, injected by MainWindowViewModel, so the Overview can embed
    // those grids as sections without loading the data a second time.
    private SaleListingViewModel? _saleListingBuild;
    public SaleListingViewModel? SaleListingBuild
    {
        get => _saleListingBuild;
        set { this.RaiseAndSetIfChanged(ref _saleListingBuild, value); value?.SetPeriodDays(CurrentPeriodDays); }
    }
    private SaleListingViewModel? _saleListingMarket;
    public SaleListingViewModel? SaleListingMarket
    {
        get => _saleListingMarket;
        set { this.RaiseAndSetIfChanged(ref _saleListingMarket, value); value?.SetPeriodDays(CurrentPeriodDays); }
    }

    // The Income & Expense tool VM, injected by MainWindowViewModel so it can be embedded as a
    // section. It keeps its own period selector.
    private IncomeExpenseViewModel? _incomeExpense;
    public IncomeExpenseViewModel? IncomeExpense
    {
        get => _incomeExpense;
        set { this.RaiseAndSetIfChanged(ref _incomeExpense, value); value?.SetPeriodDays(CurrentPeriodDays); }
    }

    private int CurrentPeriodDays => Math.Max(1, SelectedPeriod.Hours / 24);

    // ── Customizable section layout ─────────────────────────────────────────────
    //
    // ⚠️ Kept in config.json, not the preference table, and that is the point of this block. The
    // table is IN the database, so with several clients sharing one PostgreSQL server the
    // arrangement of somebody's Overview had become a shared setting: rearranging the sections on
    // the desktop rearranged them on the laptop too, which has room for fewer columns and was never
    // asked. It describes a screen, not the data — the same reasoning as the window's size and
    // position, which already live in that file.
    //
    // The old key is still read once, when nothing has been saved locally, so an installation
    // upgrading into this keeps the layout it had rather than reverting to the default. The row
    // itself is left alone: other clients on the same database may not have upgraded yet.
    private const string LayoutPrefKey = "overview.layout";
    private OverviewLayout _layout = OverviewLayout.Default();
    public OverviewLayout Layout => _layout;

    /// <summary>
    /// This client's layout: its own if it has one, otherwise the shared row it is replacing.
    ///
    /// <para>⚠️ Seeded into the local file on the way past, rather than left to fall back every
    /// time. Falling back for ever would mean a client that never customises goes on picking up
    /// whatever ANOTHER machine last saved — which is the behaviour being fixed, just deferred.</para>
    /// </summary>
    private static OverviewLayout LoadLayout(AppPreferencesService? prefs)
    {
        if (AppConfig.GetOverviewLayout() is { Length: > 0 } local)
            return OverviewLayout.FromJsonOrDefault(local);

        var shared = prefs?.Get(LayoutPrefKey);
        if (!string.IsNullOrWhiteSpace(shared))
        {
            try { AppConfig.SetOverviewLayout(shared); } catch { /* read-only config; fall back each run */ }
            return OverviewLayout.FromJsonOrDefault(shared);
        }

        return OverviewLayout.Default();
    }

    /// <summary>
    /// Whether a section is actually on the Overview grid.
    ///
    /// <para>Sections not placed by the user are disabled, and the default layout leaves four of
    /// the eleven off — so the load was querying for panels nobody could see. Every section below
    /// is gated on this. Safe because <see cref="ShowLayout"/> reloads when the layout
    /// changes, so enabling a section fills it immediately rather than showing blanks until the
    /// next refresh.</para>
    /// </summary>
    private bool Shown(string key) => _layout.Sections.Any(s => s.Key == key && s.Enabled);

    // ── Alerts for panels ─────────────────────────────────────────────────────
    //
    // An Alerts control on a panel shows the main Overview's alerts, so they are worked out once.
    // ⚠️ Whether or not this Overview's layout shows them: one that leaves them off would otherwise
    // leave every panel's list empty.

    private int _alertsWanted;

    private bool AlertsOn => Shown("Alerts") || _alertsWanted > 0;

    /// <summary>Keeps the alerts worked out until the result is disposed, for an Alerts control on a panel.</summary>
    public IDisposable WantAlerts()
    {
        if (_alertsWanted++ == 0 && !Shown("Alerts") && _firstLoad is not null) _ = LoadAsync();
        return System.Reactive.Disposables.Disposable.Create(() => _alertsWanted--);
    }

    // Raised when the layout changes; the view rebuilds its section grid in response.
    public event Action? LayoutChanged;

    // ── Which of the saved layouts this Overview shows ──────────────────────────
    //
    // ⚠️ Several Overviews can be open, each showing a layout of its own: the main window's, and
    // one in each Tool Container that lists it. The main window's choice is kept across restarts;
    // a container's starts from what the container sets each time.

    private readonly OverviewLayoutStore _layouts;
    private readonly bool _isMain;
    private string _layoutKey = OverviewLayoutStore.DefaultKey;

    /// <summary>Where the layouts are kept, for the layout editor.</summary>
    public OverviewLayoutStore Layouts => _layouts;

    /// <summary>The layout this Overview shows, by key; <see cref="OverviewLayoutStore.DefaultKey"/> for Default.</summary>
    public string LayoutKey => _layoutKey;

    /// <summary>The layouts to switch between, for the dropdown beside Customize.</summary>
    public ObservableCollection<OverviewLayoutChoice> LayoutChoices { get; } = [];

    private OverviewLayoutChoice? _selectedLayoutChoice;
    public OverviewLayoutChoice? SelectedLayoutChoice
    {
        get => _selectedLayoutChoice;
        set
        {
            // A ComboBox reports null while its list is being refilled; that isn't a choice.
            if (value is null || value == _selectedLayoutChoice) return;
            this.RaiseAndSetIfChanged(ref _selectedLayoutChoice, value);
            ShowLayout(value.Key);
        }
    }

    /// <summary>
    /// Set for a panel control showing one of the Overview's sections: this Overview shows that
    /// section and nothing else, so it loads only that section's data, and the saved layouts never
    /// change it.
    /// </summary>
    private bool _oneSection;

    public void ShowOnlySection(string sectionKey, bool load = true)
    {
        _oneSection = true;
        _layout = new OverviewLayout
        {
            Rows = 1,
            Cols = 1,
            Sections = [new OverviewPlacement { Key = sectionKey, Enabled = true }],
        };
        LayoutChanged?.Invoke();
        if (load) _ = LoadAsync();
    }

    /// <summary>Switches to another saved layout.</summary>
    public void ShowLayout(string? key)
    {
        if (_oneSection) return;
        _layoutKey = _layouts.KeyOf(key);
        if (_isMain) _layouts.MainLayout = _layoutKey;
        _layout = _layouts.Get(_layoutKey);
        FillLayoutChoices();
        LayoutChanged?.Invoke();
        // A section this layout shows and the last didn't needs its data now, not at the next refresh.
        _ = LoadAsync();
    }

    private void FillLayoutChoices()
    {
        var choices = _layouts.Choices;
        foreach (var gone in LayoutChoices.Where(c => !choices.Contains(c)).ToList()) LayoutChoices.Remove(gone);
        for (var i = 0; i < choices.Count; i++)
        {
            var at = LayoutChoices.IndexOf(choices[i]);
            if (at < 0) LayoutChoices.Insert(i, choices[i]);
            else if (at != i) LayoutChoices.Move(at, i);
        }
        _selectedLayoutChoice = LayoutChoices.FirstOrDefault(c => c.Key == _layoutKey);
        this.RaisePropertyChanged(nameof(SelectedLayoutChoice));
    }

    /// <summary>
    /// The layouts changed, here or in another Overview's editor: follow a rename, fall back to
    /// Default if this one went, and show this one's arrangement as it now is.
    /// </summary>
    private void OnLayoutsChanged(IReadOnlyDictionary<string, string> renames)
    {
        if (_oneSection) return;
        if (renames.TryGetValue(_layoutKey, out var renamed)) _layoutKey = renamed;
        var key = _layouts.KeyOf(_layoutKey);
        var layout = _layouts.Get(key);
        var moved = key != _layoutKey || layout.ToJson() != _layout.ToJson();
        _layoutKey = key;
        if (_isMain && moved) _layouts.MainLayout = key;
        FillLayoutChoices();
        if (!moved) return;
        _layout = layout;
        LayoutChanged?.Invoke();
        _ = LoadAsync();
    }

    /// <summary>
    /// What the layout editor did, opened from this Overview: the layouts are saved, and this
    /// Overview shows the one that was being edited.
    /// <para>⚠️ Local only. Writing the shared row as well would keep imposing this machine's
    /// arrangement on every other client, which is exactly what moving it to config.json was for.</para>
    /// </summary>
    public void ApplyLayoutEdits(OverviewLayoutEdits edits) => ShowLayout(_layouts.Apply(edits));

    public OverviewViewModel(AppDbContext db, AlertSettingsViewModel alertSettings,
                             AppErrorLogger errorLogger, NewsService newsService,
                             AppPreferencesService? prefs = null,
                             CorpActivityService? corpActivity = null,
                             IDbContextFactory<AppDbContext>? dbFactory = null,
                             EsiClient? esi = null,
                             StandingBuyOrderService? standingBuyOrders = null,
                             IndyFacilityCheckService? indyFacilityCheck = null,
                             OverviewLayoutStore? layouts = null,
                             bool isMain = true,
                             string? layoutKey = null)
    {
        _layouts = layouts ?? OverviewLayoutStore.Shared;
        _isMain = isMain;
        _indyFacilityCheck = indyFacilityCheck;
        _db             = db;
        _alertSettings  = alertSettings;
        _errorLogger    = errorLogger;
        _newsService    = newsService;
        _corpActivity   = corpActivity;
        _standingBuyOrders = standingBuyOrders;
        _dbFactory      = dbFactory;
        // Default is the layout there always was, seeded from the old shared row if need be; every
        // layout, Default included, is then read through the store.
        LoadLayout(prefs);
        _layoutKey      = _layouts.KeyOf(isMain ? _layouts.MainLayout : layoutKey);
        _layout         = _layouts.Get(_layoutKey);
        FillLayoutChoices();
        _layouts.Changed += OnLayoutsChanged;
        if (dbFactory is not null && esi is not null)
            _names = new ContractNameResolver(dbFactory, esi, errorLogger);

        // Restore saved period, defaulting to 30 days
        var savedHours  = UiState.GetLong(UiState.OverviewPeriodHours, 720, prefs);
        _selectedPeriod = Periods.FirstOrDefault(p => p.Hours == (int)savedHours) ?? Periods[2];

        this.WhenAnyValue(x => x.SelectedPeriod)
            .Skip(1)
            .Subscribe(p =>
            {
                UiState.SetLong(UiState.OverviewPeriodHours, p.Hours);
                SaleListingBuild?.SetPeriodDays(CurrentPeriodDays);
                SaleListingMarket?.SetPeriodDays(CurrentPeriodDays);
                IncomeExpense?.SetPeriodDays(CurrentPeriodDays);
                _ = LoadAsync();
            });

        // Auto-refresh every 60 seconds — overview only reads local DB so this is fast.
        _refreshTimer = Observable.Interval(TimeSpan.FromSeconds(60))
            .ObserveOnUi("Overview.AutoRefresh")
            .Subscribe(n => _ = LoadAsync());

        // Names in the interface language that arrive after the cards were built — a first load
        // slower than the wait for it, an SDE import — reach them on the next refresh: forgetting
        // the signature makes that refresh build the cards again rather than keep them, and
        // forgetting the personal kills' ids does the same for their rows.
        SdeNames.Changed += OnSdeNamesChanged;
    }

    private readonly IDisposable _refreshTimer;

    private void OnSdeNamesChanged()
    {
        _notificationSignature = "";
        _lastPersonalKillIds   = [];
    }

    /// <summary>
    /// For an Overview that isn't the main window's, when its tab closes: nothing keeps refreshing
    /// it, and nothing it listened to keeps it alive. The main window's lives as long as the app.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _refreshTimer.Dispose();
        SdeNames.Changed -= OnSdeNamesChanged;
        _layouts.Changed -= OnLayoutsChanged;
        if (_worklist is not null)
        {
            _worklist.PoolRows.CollectionChanged -= OnWorklistPoolChanged;
            _worklist.Needs.CollectionChanged -= OnWorklistNeedsChanged;
        }
        _db.Dispose();
    }

    private void OnWorklistPoolChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RebuildWorklistSections();
    private void OnWorklistNeedsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => this.RaisePropertyChanged(nameof(HasWorklistNeeds));


    /// <summary>
    /// The Overview's first load, run once however many callers ask for it.
    ///
    /// <para>Startup awaits this before showing the main window, so the Overview is populated when
    /// it appears rather than filling in underneath the user. The window asks for it too — a view
    /// model can reach a window without going through startup — and the cached task makes the
    /// second caller free rather than a duplicate pass over every section.</para>
    /// </summary>
    private Task? _firstLoad;
    public Task EnsureLoadedAsync() => _firstLoad ??= LoadAsync();

    // ── Worklist sections ─────────────────────────────────────────────────────
    //
    // The tool's own view model, shared rather than re-queried: a worklist run walks every
    // generator, and a second copy on the Overview would double that cost to show the same rows.
    // Set by MainWindowViewModel, like the sale-listing and income panels.

    private WorklistViewModel? _worklist;
    public WorklistViewModel? Worklist
    {
        get => _worklist;
        set
        {
            _worklist = value;
            if (value is null) return;

            // ⚠️ Plain collections rebuilt on change, NOT DataGridCollectionView slices with a
            // filter. The first attempt built filtered views here, at construction — when the
            // worklist's first refresh is still running and PoolRows is empty — and the sections
            // stayed blank after it arrived. Rebuilding on CollectionChanged is deterministic and
            // does not depend on how a filtered view reacts to a source that fills later.
            //
            // ⚠️ This makes PoolRows' notification count the cost of a refresh, which is why it
            // is a BulkObservableCollection and is replaced in one Reset. Filled item by item it
            // ran this handler once per row, and each run refilled four bound collections the
            // same way — ten seconds of frozen UI on every worklist refresh.
            value.PoolRows.CollectionChanged += OnWorklistPoolChanged;
            value.Needs.CollectionChanged    += OnWorklistNeedsChanged;

            RebuildWorklistSections();
            BuildGroupedViews();
            this.RaisePropertyChanged(nameof(WorklistNeeds));
            this.RaisePropertyChanged(nameof(HasWorklistNeeds));
        }
    }

    public BulkObservableCollection<WorklistRowVm> WorklistAll  { get; } = [];
    public BulkObservableCollection<WorklistRowVm> WorklistBuy  { get; } = [];
    public BulkObservableCollection<WorklistRowVm> WorklistHaul { get; } = [];
    public BulkObservableCollection<WorklistRowVm> WorklistJobs { get; } = [];

    /// <summary>
    /// The All section and Station Needs, grouped the way the tool groups them — by task kind and
    /// by station. The grouping is what makes a mixed list readable; a dashboard copy without it
    /// is just a longer list.
    ///
    /// <para>Built once the worklist is attached, as views over the collections above. Buy, Haul
    /// and Jobs are deliberately ungrouped: every row in them is the same kind, so grouping would
    /// add one header that repeats the section title.</para>
    /// </summary>
    private DataGridCollectionView? _worklistAllView;
    private DataGridCollectionView? _worklistNeedsView;

    public DataGridCollectionView? WorklistAllView   => _worklistAllView;
    public DataGridCollectionView? WorklistNeedsView => _worklistNeedsView;


    /// <summary>
    /// Keeps the group key first in each grouped view's sort, so sorting a column reorders rows
    /// INSIDE the groups and never moves the groups themselves.
    ///
    /// <para>⚠️ Without this, clicking a header replaces the sort outright and the grid regroups
    /// around the new order — the groups shuffle and the panel looks like it sorted at random.
    /// The tool solves it the same way; this is that logic for the Overview's two grouped
    /// sections.</para>
    /// </summary>
    private bool _pinningGroups;

    private void PinGroupOrder(DataGridCollectionView view, string groupPath)
    {
        if (_pinningGroups) return;                    // the insert below re-raises this
        var sorts = view.SortDescriptions;
        if (sorts.Count > 0 && sorts[0].PropertyPath == groupPath) return;

        _pinningGroups = true;
        try   { sorts.Insert(0, DataGridSortDescription.FromPath(groupPath)); }
        finally { _pinningGroups = false; }
    }

    private void BuildGroupedViews()
    {
        if (_worklist is null || _worklistAllView is not null) return;

        _worklistAllView = new DataGridCollectionView(WorklistAll);
        _worklistAllView.GroupDescriptions.Add(
            new DataGridPathGroupDescription(nameof(WorklistRowVm.KindText)));

        _worklistAllView.SortDescriptions.CollectionChanged += (_, _) =>
            PinGroupOrder(_worklistAllView, nameof(WorklistRowVm.KindRank));
        PinGroupOrder(_worklistAllView, nameof(WorklistRowVm.KindRank));

        _worklistNeedsView = new DataGridCollectionView(_worklist.Needs);
        _worklistNeedsView.GroupDescriptions.Add(
            new DataGridPathGroupDescription(nameof(StationNeedRowVm.Station)));

        _worklistNeedsView.SortDescriptions.CollectionChanged += (_, _) =>
            PinGroupOrder(_worklistNeedsView, nameof(StationNeedRowVm.Station));
        PinGroupOrder(_worklistNeedsView, nameof(StationNeedRowVm.Station));

        this.RaisePropertyChanged(nameof(WorklistAllView));
        this.RaisePropertyChanged(nameof(WorklistNeedsView));
    }

    /// <summary>The needs report is the tool's own collection — no slicing needed, so no copy.</summary>
    public ObservableCollection<StationNeedRowVm>? WorklistNeeds => _worklist?.Needs;
    public bool HasWorklistNeeds => _worklist?.Needs.Count > 0;

    private void RebuildWorklistSections()
    {
        if (_worklist is null) return;

        // ⚠️ One notification each. These are bound to Overview panels, so an item-by-item fill
        // lays each panel out once per row — and this method is itself driven by PoolRows
        // changing, so the two together were quadratic.
        WorklistAll .ResetTo(_worklist.PoolRows);
        WorklistBuy .ResetTo(_worklist.PoolRows.Where(r => r.IsBuy));
        WorklistHaul.ResetTo(_worklist.PoolRows.Where(r => r.IsHaul));
        WorklistJobs.ResetTo(_worklist.PoolRows.Where(r => r.IsJob));
    }
    private bool _loadPending;

    /// <summary>
    /// Panels that did not load, kept so the header can say so.
    ///
    /// <para>⚠️ The Overview is a grid of independent panels, so each catches its own failure
    /// rather than taking the others down with it. That part is right. What was missing was any
    /// sign on screen that a panel is empty because it broke rather than because there is
    /// nothing to show — the header read "Loaded in 340 ms" either way.</para>
    /// </summary>
    private readonly List<string> _panelFailures = [];

    /// <summary>Its tab closed. A load still under way finds what it reads from gone; that is no fault to log.</summary>
    private bool _disposed;

    private void PanelFailed(string panel, Exception ex)
    {
        if (_disposed) return;
        _errorLogger.Log("OverviewViewModel", panel, ex);
        _panelFailures.Add(panel);
    }

    public async Task LoadAsync()
    {
        // If a load is already running, mark that another is needed and let the current run
        // re-run when it finishes — so changing the period (or a refresh tick) always applies.
        if (_disposed) return;
        if (IsLoading) { _loadPending = true; return; }
        IsLoading = true;
        try
        {
            do
            {
                _loadPending = false;
                await LoadCoreAsync();
            } while (_loadPending && !_disposed);
        }
        finally { IsLoading = false; }
    }

    /// <summary>
    /// Runs a database query on the threadpool.
    ///
    /// Microsoft.Data.Sqlite has no real async I/O: ToListAsync and its siblings block the
    /// calling thread for the whole query however async the signature looks. This view model is
    /// driven from the UI thread — including a 60-second auto-refresh — so every one of those
    /// awaits froze the window for its duration. Measured at 5,351 ms across ten sections, with
    /// no single query at fault; it was simply all of it, on the wrong thread.
    ///
    /// The continuation still resumes on the UI thread, so assignments and collection updates
    /// after the await stay exactly as they were.
    /// </summary>
    private static Task<T> Off<T>(Func<Task<T>> query) => Task.Run(query);

    /// <summary>
    /// Every dismissal made this session, by key. A refresh reads its rows over several seconds
    /// and swaps the list at the end; an alert dismissed in between was read as open and came
    /// back for a minute. Never pruned: a dismissed alert does not come undone, and the set is tiny.
    /// </summary>
    private readonly HashSet<string> _dismissedDuringLoad = new(StringComparer.Ordinal);

    /// <summary>
    /// A write made from a click, on a context of its own.
    ///
    /// <para>⚠️ Not on the shared context: the refresh runs its queries on that from a pool thread
    /// for seconds at a time, and a dismissal landing in the middle of one threw "a second
    /// operation was started on this context" — the click did nothing and the alert stayed.</para>
    /// </summary>
    private async Task ExecuteAsync(FormattableString sql)
    {
        if (_dbFactory is null) { await _db.Database.ExecuteSqlInterpolatedAsync(sql); return; }
        await using var db = await _dbFactory.CreateDbContextAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(sql);
    }


    private async Task LoadCoreAsync()
    {
        // Step() names the section under way, which shows as progress text while the Overview
        // builds. The per-section timings this used to log to the error log are gone — they had
        // served their purpose (664 database contexts building tooltips nobody had opened) and
        // were filling the log on every refresh.
        _panelFailures.Clear();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // Section timing, reinstated but quiet: only a slow section is logged, so this cannot
        // fill the error log the way the old per-section timings did.
        //
        // ⚠️ This is WALL CLOCK for the section, not UI-thread blocking: it includes time spent
        // awaiting queries that Off() put on the threadpool, during which the UI thread is free.
        // A slow section here is a lead, not a verdict — UiStallMonitor is what says whether the
        // window actually froze. Worded accordingly, because reading it the other way sends you
        // hunting for a freeze that isn't there.
        const int SlowSectionMs = 250;
        var sectionAt   = 0L;
        var sectionName = OverviewText.StepQueryingScope;

        void Step(string next)
        {
            var now  = sw.ElapsedMilliseconds;
            var took = now - sectionAt;
            // Timing still runs — it costs a subtraction — but reporting is behind the switch,
            // because a section over the threshold is a lead for someone investigating, not a
            // fault worth a row in the log of every session. See PerfDiagnostics.
            if (PerfDiagnostics.OverviewSections && took >= SlowSectionMs)
                _errorLogger.Log(nameof(OverviewViewModel), "Slow Overview section",
                    $"\"{sectionName}\" took {took:N0} ms (wall clock, background queries included).");
            if (took >= 100) StartupTrace.Mark($"Overview section \"{sectionName}\": {took:N0} ms");

            sectionAt   = now;
            sectionName = next;
            LoadStatus  = next;
        }

        LoadStatus = OverviewText.StepQueryingScope;
        try
        {
            if (AlertsOn) await _alertSettings.LoadAsync();

            // ── Scope ─────────────────────────────────────────────────────────
            // Only characters we have auth tokens for (i.e. authenticated characters).
            var charIds = await Off(() => _db.Characters.AsNoTracking()
                .Where(c => c.RefreshToken != "")
                .Select(c => c.Id)
                .ToListAsync());

            // Only personal corporations (IsPersonal = true). Corp data is stored
            // with OwnerType = "corporation" (not "corp").
            var corpIds = await Off(() => _db.Corporations.AsNoTracking()
                .Where(c => c.IsPersonal)
                .Select(c => (long)c.Id)
                .ToListAsync());

            if (charIds.Count == 0 && corpIds.Count == 0)
            {
                ResetAllMetrics();
                LoadStatus = OverviewText.StatusNoCharacters;
                return;
            }

            var cutoff = DateTimeOffset.UtcNow.AddHours(-_selectedPeriod.Hours);

            // Start news fetch in the background immediately — it hits the network and is
            // the slowest step. We await it last so everything else renders first.
            var newsTask = Shown("News") ? _newsService.GetNewsAsync() : null;

            // Per-owner list — avoids List<long>.Contains() which EF Core 9 SQLite
            // fails to translate. Corp OwnerType must be "corporation" to match the DB.
            var owners = charIds.Select(id => ("character", id))
                                .Concat(corpIds.Select(id => ("corporation", id)))
                                .ToList();

            // Which owners each group of sections should query. Empty when the panel that
            // consumes them is not on the grid, which makes every per-owner loop below a no-op
            // and leaves its aggregate at zero — no restructuring, and nothing queried for a
            // panel nobody can see. Both are among the sections the default layout leaves off.
            List<(string, long)> activityOwners =
                Shown("ActivitySummary") ? owners : [];
            List<(string, long)> pieOwners =
                Shown("IncomePie") || Shown("ExpensePie") ? owners : [];

            // ── Market transactions ────────────────────────────────────────────
            Step(OverviewText.StepMarketTransactions);
            // Aggregate in SQL with date filter — avoids loading all rows and the
            // DateTimeOffset LINQ translation bug. UnitPrice stored as TEXT so CAST
            // to REAL for arithmetic; result arrives as double, converted to decimal.
            //
            // ⚠️ Every transaction, with nothing filtered out. This panel and the income pie
            // both print a figure called "Market Sales", and two different numbers under one
            // name is a defect however well each is justified on its own. The pie reads the
            // wallet journal, which records what the wallet received and knows nothing about
            // any marking done elsewhere in the app; this reads the transaction log, which is
            // the same events from the other side. Left alone they agree to the ISK — measured
            // per owner across 7, 30, 90 and 180 day windows.
            //
            // Sales the Sales Tracker has marked "not for profit" used to be subtracted here.
            // That is a profit question and this is not a profit figure: it is a summary of
            // what happened in the period. The mark still does its job everywhere profit is
            // actually reckoned — the Sales Tracker's own totals and the Sale Posting tool.
            decimal mktSellTotal = 0m, mktBuyTotal = 0m;
            int     mktSellCnt   = 0,  mktBuyCnt   = 0;
            // ⚠️ One query for every owner, not one each. Run one after another, thirty-odd owners
            // took seconds on a database busy with everything else the app reads as it starts, and
            // this section was the longest part of the Overview's first load. The owners are ids we
            // hold, written in as numbers, the same way the kills query below does.
            if (activityOwners.Count > 0)
            {
#pragma warning disable EF1002, EF1003
                var s = await Off(() => _db.Database.SqlQueryRaw<TxnSummary>(
                    $"""
                    SELECT
                        COALESCE(SUM(CASE WHEN "IsBuy" = FALSE THEN "Quantity" * CAST("UnitPrice" AS DOUBLE PRECISION) ELSE 0.0 END), 0.0) AS "SellTotal",
                        COALESCE(SUM(CASE WHEN "IsBuy" = FALSE THEN 1 ELSE 0 END), 0)                                          AS "SellCount",
                        COALESCE(SUM(CASE WHEN "IsBuy" = TRUE THEN "Quantity" * CAST("UnitPrice" AS DOUBLE PRECISION) ELSE 0.0 END), 0.0) AS "BuyTotal",
                        COALESCE(SUM(CASE WHEN "IsBuy" = TRUE THEN 1 ELSE 0 END), 0)                                          AS "BuyCount"
                    FROM "EsiWalletTransactions"
                    WHERE ({OwnersSql(activityOwners)}) AND "Date" >= {"{0}"}
                    """, cutoff
                ).FirstOrDefaultAsync());
#pragma warning restore EF1002, EF1003

                if (s != null)
                {
                    mktSellTotal = (decimal)s.SellTotal;
                    mktSellCnt   = s.SellCount;
                    mktBuyTotal  = (decimal)s.BuyTotal;
                    mktBuyCnt    = s.BuyCount;
                }
            }
            MktSellCount = mktSellCnt.ToString("N0");
            MktSellIsk   = FormatIsk(mktSellTotal);
            MktBuyCount  = mktBuyCnt.ToString("N0");
            MktBuyIsk    = FormatIsk(mktBuyTotal);

            // ── Active market orders ───────────────────────────────────────────
            Step(OverviewText.StepMarketOrders);
            // One query for every owner, as the transactions above.
            var (orderChars, orderCorps) = OwnerIds(activityOwners);
            var orders = activityOwners.Count == 0 ? [] : (await Off(() => _db.EsiMarketOrders.AsNoTracking()
                    .Where(o => !o.IsHistory
                             && (o.OwnerType == "character" && orderChars.Contains(o.OwnerId)
                              || o.OwnerType == "corporation" && orderCorps.Contains(o.OwnerId)))
                    .Select(o => new { o.IsBuyOrder, o.VolumeRemain, o.Price })
                    .ToListAsync()))
                .Select(o => (IsBuy: o.IsBuyOrder, VolRemain: o.VolumeRemain, o.Price)).ToList();

            decimal sellOrderIsk = 0m, buyOrderIsk = 0m;
            int     sellOrderCnt = 0,  buyOrderCnt  = 0;
            foreach (var (isBuy, vol, price) in orders)
            {
                if (isBuy) { buyOrderCnt++;  buyOrderIsk  += price * vol; }
                else       { sellOrderCnt++; sellOrderIsk += price * vol; }
            }
            SellOrderCount = sellOrderCnt.ToString("N0");
            SellOrderIsk   = FormatIsk(sellOrderIsk);
            BuyOrderCount  = buyOrderCnt.ToString("N0");
            BuyOrderIsk    = FormatIsk(buyOrderIsk);

            // ── Contracts ─────────────────────────────────────────────────────
            Step(OverviewText.StepContracts);
            //
            // ⚠️ Only contracts WE issued. ESI returns every contract an owner could act on, and
            // for a corporation that includes everything assigned to its alliance: 73 of the 77
            // "outstanding" this once showed were other people's alliance contracts, fetched
            // through the personal corporation. A summary of our activity is what we are doing,
            // not what we could accept.
            //
            // Deduped by contract id, because a corp contract issued by one of our characters
            // comes back under the character and under the corporation.
            var contracts = new HashSet<int>();
            foreach (var (ot, oid) in activityOwners)
            {
                var corpId = (int)oid;
                var open = _db.EsiContracts.AsNoTracking()
                    .Where(c => c.OwnerType == ot && c.OwnerId == oid && c.Status == "outstanding");
                open = ot == "character"
                    ? open.Where(c => c.IssuerId == oid)
                    : open.Where(c => c.ForCorporation && c.IssuerCorporationId == corpId);

                contracts.UnionWith(await Off(() => open.Select(c => c.ContractId).ToListAsync()));
            }

            CtrActiveCount = contracts.Count.ToString("N0");

            // ── Industry jobs ──────────────────────────────────────────────────
            Step(OverviewText.StepIndustryJobs);
            // One query for every owner, as the transactions above.
            var jobs = activityOwners.Count == 0 ? [] : (await Off(() => _db.EsiIndustryJobs.AsNoTracking()
                    .Where(j => j.OwnerType == "character" && orderChars.Contains(j.OwnerId)
                             || j.OwnerType == "corporation" && orderCorps.Contains(j.OwnerId))
                    .Select(j => new { j.Status, j.CompletedDate })
                    .ToListAsync()))
                .Select(j => (j.Status, Completed: j.CompletedDate)).ToList();

            ActiveJobCount    = jobs.Count(j => j.Status == "active").ToString("N0");
            CompletedJobCount = jobs.Count(j => j.Status == "delivered" &&
                                               j.Completed.HasValue && j.Completed.Value >= cutoff)
                                    .ToString("N0");

            // ── Kill mails ─────────────────────────────────────────────────────
            // Losses = distinct killmails where one of our characters is the victim; kills =
            // where one of our characters is an attacker but not the victim. KillMailDetails
            // only exist for killmails we hold (from character OR corp refs), so two aggregate
            // queries replace the old per-character/per-corp loop (much faster).
            Step(OverviewText.StepKillsLosses);
            int totalKills = 0, totalLosses = 0;
            if (activityOwners.Count > 0 && charIds.Count > 0)
            {
                var cutoffStr  = DateTimeOffset.UtcNow.AddHours(-SelectedPeriod.Hours)
                    .UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss");
                var charIdList = string.Join(",", charIds);
#pragma warning disable EF1002, EF1003
                totalLosses = await Off(() => _db.Database.SqlQueryRaw<int>($"""
                    SELECT CAST(COUNT(DISTINCT d."KillMailId") AS INTEGER) AS "Value"
                    FROM "KillMailDetails" d
                    WHERE d."KillMailTime" >= '{cutoffStr}' AND d."VictimCharId" IN ({charIdList})
                    """).FirstAsync());
                // Non-correlated IN-subquery: computes the attacker killmail set once. A
                // correlated EXISTS here scans the attackers table per killmail (~26s at the
                // 100k rows it had then).
                //
                // That table is now 7.8M rows, and the sub-query below was itself a full scan
                // costing ~600 ms on every 60-second refresh until
                // IX_KillMailAttackers_CharacterId (CharacterId, KillMailId) was added — it
                // covers this query outright, taking it under a millisecond.
                totalKills = await Off(() => _db.Database.SqlQueryRaw<int>($"""
                    SELECT CAST(COUNT(DISTINCT d."KillMailId") AS INTEGER) AS "Value"
                    FROM "KillMailDetails" d
                    WHERE d."KillMailTime" >= '{cutoffStr}'
                      AND d."VictimCharId" NOT IN ({charIdList})
                      AND d."KillMailId" IN (SELECT a."KillMailId" FROM "KillMailAttackers" a
                                             WHERE a."CharacterId" IN ({charIdList}))
                    """).FirstAsync());
#pragma warning restore EF1002, EF1003
            }

            ShipKillCount = totalKills.ToString("N0");
            ShipLossCount = totalLosses.ToString("N0");

            // ── Personal killmails section (bound to the same period) ───────────
            Step(OverviewText.StepPersonalKillmails);
            await LoadPersonalKillsAsync(charIds, Math.Max(1, SelectedPeriod.Hours / 24));

            // ── Standing projects section ───────────────────────────────────────
            Step(OverviewText.StepStandingProjects);
            await LoadStandingProjectsAsync();

            // ── Standing buy orders section ─────────────────────────────────────
            // Worklist sections. Staleness-guarded rather than run every time: a worklist run walks
            // every generator, and the Overview reloads once a minute.
            if (Worklist is not null &&
                (Shown("WorklistAll") || Shown("WorklistBuy") || Shown("WorklistHaul") ||
                 Shown("WorklistJobs") || Shown("WorklistNeeds")))
            {
                Step(OverviewText.StepWorklist);
                // ⚠️ Started, not waited for. The sections fill themselves as the list's rows
                // change (RebuildWorklistSections), so nothing here needs the build finished — and
                // waiting held the whole Overview, and so the main window at startup, for the
                // longest thing the app does: a full worklist build, every generator.
                var worklist = Worklist;
                var needs = Shown("WorklistNeeds");
                _ = WorklistInBackgroundAsync();

                async Task WorklistInBackgroundAsync()
                {
                    try
                    {
                        await worklist.RefreshIfStaleAsync(TimeSpan.FromMinutes(5));
                        // The needs report is loaded lazily by the tool when its tab is opened, which
                        // the Overview never does — without this the section stays empty forever.
                        if (needs) await worklist.EnsureNeedsLoadedAsync();
                    }
                    catch (Exception ex) { PanelFailed(OverviewText.StepWorklist, ex); }
                }
            }

            Step(OverviewText.StepStandingBuyOrders);
            await LoadStandingBuyOrdersAsync();

            Step(OverviewText.StepOrders);
            await LoadOrdersAsync();

            // ── Wallet journal — pie chart categorisation ──────────────────────
            Step(OverviewText.StepJournal);
            // Summed per RefType in SQL, across every owner, with ISK moved between the player's
            // own wallets left out — the same figures the Income & Expense tool shows.
            var journalByType = await Off(() => WalletJournalTotals.ByRefTypeAsync(_db, pieOwners, cutoff));

            Step(OverviewText.StepCharts);
            BuildPieCharts(WalletCategorizer.Categorize(journalByType));

            Step(OverviewText.StepAlerts);
            if (AlertsOn) await EvaluateAlertsAsync(charIds);

            Step(OverviewText.StepNews);
            if (newsTask is not null)
            {
                var newsItems = await newsTask;
                NewsItems.Clear();
                foreach (var item in newsItems) NewsItems.Add(new NewsItemVm(item));
                HasNews = NewsItems.Count > 0;
                this.RaisePropertyChanged(nameof(NoNews));
            }

            Step(OverviewText.StepNotifications);
            if (Shown("Notifications")) await LoadNotificationsAsync();

            Step("done");   // closes out the last section so it is timed like the rest
            LoadStatus = string.Format(OverviewText.StatusLoaded, sw.ElapsedMilliseconds, owners.Count, _selectedPeriod.Label);
            if (_panelFailures.Count > 0)
                LoadStatus += " — " + string.Format(OverviewText.StatusPanelsFailed, string.Join(", ", _panelFailures));
        }
        catch (Exception) when (_disposed)
        {
            // Closed while it loaded: nothing shows it any more.
        }
        catch (Exception ex)
        {
            _errorLogger.Log("OverviewViewModel", "LoadAsync", ex);
            SetLoadStatus(string.Format(CommonText.ErrorWithMessage, ex.Message), failed: true);
        }
    }

    // ── Notifications (one per NotificationId, within the selected period) ─────────
    /// <summary>Identifies the notification set last put on screen, so an unchanged refresh can
    /// skip rebuilding it. On a 60-second auto-refresh most passes change nothing.</summary>
    private string _notificationSignature = "";

    /// <summary>
    /// ⚠️ Threadpool only. Everything here — both queries, name resolution and the whole
    /// formatting loop — used to run on the UI thread, because this section is awaited directly
    /// rather than through <see cref="Off"/>. SQLite's async is synchronous underneath, and the
    /// loop formats up to a thousand rows, so the cost landed on the UI thread in full and froze
    /// the window for seconds on every refresh.
    ///
    /// <para>Returns null when there is nothing to do: not wired, failed, or the same
    /// notifications as last time.</para>
    /// </summary>
    private async Task<List<NotificationBoxVm>?> BuildNotificationBoxesAsync()
    {
        if (_names is null || _dbFactory is null) return null;   // not wired for name resolution/formatting
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            // Honour the Overview period dropdown. EF converts the DateTimeOffset parameter to the
            // stored text format, so this comparison matches the way Timestamp is persisted.
            object cutoff = DateTimeOffset.UtcNow.AddDays(-CurrentPeriodDays);

            // The period is the real bound; LIMIT is only a safety backstop set well above the
            // notification volume of a normal period, so it doesn't clip the selected window
            // (previously LIMIT 200 clipped a 30-day view to ~8-9 days for busy corps). It still
            // caps a pathological volume, since the list isn't virtualized and every loaded row is
            // formatted on each refresh.
#pragma warning disable EF1002, EF1003
            // ⚠️ "Unread if unread for anyone" needs a different function per engine.
            // IsRead is an INTEGER on SQLite, where MIN over 0 and 1 says exactly that; on
            // PostgreSQL it is a real boolean and min(boolean) does not exist. bool_and is the
            // same statement in that engine's terms, and returns a boolean, which is what the
            // entity's property expects to read back.
            var anyUnread = AppDb.AllTrue("\"IsRead\"");

            var rows = await db.EsiNotifications.FromSqlRaw(   // NOSONAR - AppDb.AllTrue is one of two fixed SQL functions; the cutoff is a parameter.
                    "SELECT MIN(\"CharacterId\") AS \"CharacterId\", \"NotificationId\", \"Type\", \"SenderId\", \"SenderType\", " +
                    "\"Timestamp\", " + anyUnread + " AS \"IsRead\", \"Text\" FROM \"EsiNotifications\" " +
                    "WHERE \"Timestamp\" >= {0} " +
                    "GROUP BY \"NotificationId\", \"Type\", \"SenderId\", \"SenderType\", " +
                    "\"Timestamp\", \"Text\" " +
                    "ORDER BY \"Timestamp\" DESC LIMIT 1000", cutoff)
                .AsNoTracking().ToListAsync();

            // Nothing new? Then neither the formatting below nor the collection rebuild that
            // follows it is worth doing. Read state is included so marking one read still shows.
            var signature = string.Join(',', rows.Select(r => $"{r.NotificationId}:{(r.IsRead ? 1 : 0)}"));
            if (signature == _notificationSignature) return null;
            _notificationSignature = signature;

            var ids = rows.Select(r => r.NotificationId).ToList();
            var recipients = ids.Count == 0
                ? new List<(long NotificationId, long CharacterId)>()
                : (await db.EsiNotifications.FromSqlRaw(   // NOSONAR - the ids are the database's longs.
                        $"SELECT * FROM \"EsiNotifications\" WHERE \"NotificationId\" IN ({string.Join(",", ids)})")
                    .AsNoTracking().Select(n => new { n.NotificationId, n.CharacterId }).ToListAsync())
                  .Select(x => (x.NotificationId, x.CharacterId)).ToList();
#pragma warning restore EF1002, EF1003

            var recipientsByNotif = recipients.GroupBy(x => x.NotificationId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.CharacterId).Distinct().ToList());

            // Every card's facts — names, items, systems, stations, structures — worked out in one
            // pass for the whole list, the same way the Notifications tool reads each one.
            var bodies = await NotificationBody.BuildManyAsync(
                [.. rows.Select(r => (r.Type, (string?)r.Text))], _names, _dbFactory);

            // The character each came to, for the cards that say whom it was for (standings).
            var characterNames = await _names.ResolveAsync(recipients.Select(x => x.CharacterId).Distinct());

            var boxes = new List<NotificationBoxVm>(rows.Count);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var (iconPath, glyph) = NotificationSummary.Icon(
                    r.Type, r.SenderId, r.SenderType, NotificationSummary.Parse(r.Text));

                NotifValueVm? recipient = null;
                if (recipientsByNotif.TryGetValue(r.NotificationId, out var cids) && cids.Count == 1)
                    recipient = new NotifValueVm
                    {
                        Text    = characterNames.TryGetValue(cids[0], out var cn) && cn.Length > 0 ? cn : string.Format(OverviewText.CharacterIdNumbered, cids[0]),
                        IconUrl = $"characters/{cids[0]}/portrait?size=32",
                    };

                boxes.Add(new NotificationBoxVm
                {
                    NotificationId = r.NotificationId,
                    Title          = NotificationTitles.For(r.Type),
                    AgeText        = NotificationSummary.Age(r.Timestamp),
                    IsUnread       = !r.IsRead,
                    Lines          = NotificationBrief.For(r.Type, bodies[i], recipient),
                    IconPath       = iconPath,
                    FallbackGlyph  = glyph,
                });
            }

            return boxes;
        }
        catch (Exception ex)
        {
            _errorLogger.Log("OverviewViewModel", "LoadNotifications", ex);

            // A failed pass must not leave the signature claiming the screen is up to date.
            _notificationSignature = "";
            return null;
        }
    }

    private async Task LoadNotificationsAsync()
    {
        // Task.Run, not a bare call: an async method runs on its caller until it genuinely
        // suspends, and SQLite's async suspends for nothing — a bare call would put the queries
        // and the formatting straight back onto the UI thread. Same reasoning as Off().
        var boxes = await Task.Run(BuildNotificationBoxesAsync);
        if (boxes is null) return;   // nothing to do, or unchanged since last refresh

        // The only part that must be here. Everything above it is off the UI thread now.
        // Icons are not fetched here: each card asks for its own when it is first shown.
        RecentNotifications = boxes;
        HasNotifications    = boxes.Count > 0;
        this.RaisePropertyChanged(nameof(NoNotifications));
    }

    // ── Personal killmails ────────────────────────────────────────────────────
    private async Task LoadPersonalKillsAsync(List<long> charIds, int days)
    {
        // Skip the (heavier) listing query entirely unless the section is on the grid.
        if (!Shown("PersonalKillmails") || _corpActivity is null || charIds.Count == 0)
        {
            _lastPersonalKillIds = [];
            PersonalKills.Clear();
            HasPersonalKills = false;
            this.RaisePropertyChanged(nameof(NoPersonalKills));
            PersonalKillCount = PersonalLossCount = "0";
            PersonalKillIsk = PersonalLossIsk = CorpActivityViewModel.FormatIskStatic(0m);
            return;
        }

        List<CorpActivityService.Activity24hKillRow> rows;
        try { rows = await _corpActivity.GetPersonalKillsForPeriodAsync(charIds, days); }
        catch (Exception ex) { PanelFailed("LoadPersonalKills", ex); return; }

        int kills  = rows.Count(r => !r.IsLoss);
        int losses = rows.Count(r => r.IsLoss);
        PersonalKillCount = kills.ToString("N0");
        PersonalLossCount = losses.ToString("N0");
        PersonalKillIsk   = CorpActivityViewModel.FormatIskStatic(rows.Where(r => !r.IsLoss).Sum(r => r.IskValue));
        PersonalLossIsk   = CorpActivityViewModel.FormatIskStatic(rows.Where(r => r.IsLoss).Sum(r => r.IskValue));

        // If the set of killmails is unchanged since the last refresh, keep the existing rows
        // (and their already-loaded images) instead of rebuilding + re-downloading every 60s.
        var ids = rows.Select(r => r.KillMailId).ToHashSet();
        if (ids.SetEquals(_lastPersonalKillIds))
        {
            HasPersonalKills = rows.Count > 0;
            this.RaisePropertyChanged(nameof(NoPersonalKills));
            return;
        }

        // The rows take their hull and place names once, as they are built.
        await SdeNames.EnsureLoadedAsync();
        _lastPersonalKillIds = ids;

        PersonalKills.Clear();
        foreach (var r in rows) PersonalKills.Add(new Activity24hKillRowVm(r));
        HasPersonalKills = PersonalKills.Count > 0;
        this.RaisePropertyChanged(nameof(NoPersonalKills));
        _ = Task.WhenAll(PersonalKills.Select(k => k.LoadImagesAsync()));
    }

    // ── Standing projects ─────────────────────────────────────────────────────
    private async Task LoadStandingProjectsAsync()
    {
        if (_corpActivity is null || !Shown("StandingProjects"))
        {
            StandingProjects.Clear();
            HasStandingProjects = false;
            this.RaisePropertyChanged(nameof(NoStandingProjects));
            return;
        }

        try
        {
            // The rows name items and places as the interface does, and a rule's label is worded
            // inside BuildMaintainGridRowsAsync, so the names are in before the first build.
            await SdeNames.EnsureLoadedAsync();

            // Off() like every other query in this view model: awaited directly, SQLite's
            // synchronous-underneath async would run both this and the per-corp grid builds on
            // the UI thread.
            var corpIds = await Off(() => _db.CorpStandingProjects.AsNoTracking()
                .Select(sp => sp.CorporationId).Distinct().ToListAsync());

            var rows = new List<StandingProjectGridRow>();
            foreach (var corpId in corpIds)
                rows.AddRange(await Off(() => _corpActivity!.BuildMaintainGridRowsAsync(corpId)));

            // Sorted by SeverityRank, matching the Standing Buy Orders panel: red
            // first, orange second, then grey, then healthy. The rank is derived
            // alongside the status colour so the order always follows what is on
            // screen — an inactive project that is also nearly complete shows orange,
            // and sorts as orange.
            var ordered = rows
                .Select(r => new StandingProjectRowVm(r, _ => { }, _ => { }))
                .OrderBy(v => v.SeverityRank)
                .ThenBy(v => v.DescriptionText)
                .ToList();

            StandingProjects.Clear();
            foreach (var vm in ordered) StandingProjects.Add(vm);
            HasStandingProjects = StandingProjects.Count > 0;
            this.RaisePropertyChanged(nameof(NoStandingProjects));
        }
        catch (Exception ex) { PanelFailed("LoadStandingProjects", ex); }
    }

    // ── Standing buy orders ───────────────────────────────────────────────────
    /// <summary>
    /// Outstanding orders, across every store and the ones entered by hand.
    ///
    /// <para>Active only, meaning Status "pending" — the same definition the Order Tracker's
    /// default filter and the Stores tab both use, so the three cannot disagree about what is
    /// still open.</para>
    /// </summary>
    private async Task LoadOrdersAsync()
    {
        bool enabled = _dbFactory is not null
                    && _layout.Sections.Any(s => s.Key == "Orders" && s.Enabled);
        if (!enabled)
        {
            Orders.Clear();
            HasOrders = false;
            this.RaisePropertyChanged(nameof(NoOrders));
            return;
        }

        try
        {
            // ⚠️ Off() like every other section. This is two queries against a table that grows
            // with every order ever placed; run inline they land on the UI thread and show up as
            // a hitch on every overview refresh.
            var rows = await Off(async () =>
            {
                await using var db = await _dbFactory!.CreateDbContextAsync();

                // ⚠️ Only Status is pushed into SQL. CreatedAt is a DateTimeOffset, which EF
                // cannot translate against SQLite, so the ordering below happens in memory.
                var open = await db.TrackedOrders.AsNoTracking()
                    .Where(o => o.Status == "pending")
                    .ToListAsync();

                var typeIds = open.Select(o => o.TypeId).Distinct().ToList();
                var names = await db.SdeTypes.AsNoTracking()
                    .Where(t => typeIds.Contains(t.TypeId))
                    .ToDictionaryAsync(t => t.TypeId, t => t.Name);

                // The item in the interface language: the row only shows it (sort and copy
                // follow the shown name), and the order itself keys on TypeId.
                await SdeNames.EnsureLoadedAsync();

                // Newest first. Ordered on the tick count rather than the displayed date, which
                // is day-resolution only and would leave same-day orders in whatever sequence
                // the query happened to return them.
                return open
                    .Select(o => new OrderSummaryRowVm(o, names.TryGetValue(o.TypeId, out var n) ? SdeNames.Type(o.TypeId, n) : ""))
                    .OrderByDescending(v => v.CreatedSort)
                    .ToList();
            });

            Orders.Clear();
            foreach (var vm in rows) Orders.Add(vm);
            _ = Task.WhenAll(rows.Select(r => r.LoadIconAsync()));   // one batch, off the cache after the first time
            HasOrders = Orders.Count > 0;
            this.RaisePropertyChanged(nameof(NoOrders));
        }
        catch (Exception ex) { PanelFailed("LoadOrders", ex); }
    }

    private async Task LoadStandingBuyOrdersAsync()
    {
        bool enabled = _standingBuyOrders is not null
                    && _layout.Sections.Any(s => s.Key == "StandingBuyOrders" && s.Enabled);
        if (!enabled)
        {
            StandingBuyOrders.Clear();
            HasStandingBuyOrders = false;
            this.RaisePropertyChanged(nameof(NoStandingBuyOrders));
            return;
        }

        try
        {
            // ⚠️ Off() like every other section: awaiting the service directly ran its queries on
            // the UI thread, which showed up as a quarter-second hitch once a minute and grows
            // with every standing order defined.
            var rows = await Off(() => _standingBuyOrders!.BuildGridRowsAsync());

            // Anything wrong floats to the top: missing first, then running low or
            // nearly expired, then the healthy ones. A panel this size is only worth
            // the space if the problems are the part you can see without scrolling.
            // Sorted by SeverityRank, which the row view model derives alongside its
            // status colour — red first, orange second, healthy last. Ordering the
            // view models rather than the records keeps sort and colour from drifting.
            var ordered = rows
                .Select(r => new StandingBuyOrderRowVm(r))
                .OrderBy(v => v.SeverityRank)
                .ThenBy(v => v.TypeName)
                .ToList();

            StandingBuyOrders.Clear();
            foreach (var vm in ordered) StandingBuyOrders.Add(vm);
            HasStandingBuyOrders = StandingBuyOrders.Count > 0;
            this.RaisePropertyChanged(nameof(NoStandingBuyOrders));
        }
        catch (Exception ex) { PanelFailed("LoadStandingBuyOrders", ex); }
    }

    // ── DTOs for raw SQL results ──────────────────────────────────────────────

    /// <summary>The character and corporation ids among <paramref name="owners"/>, for one query over them all.</summary>
    private static (List<long> Characters, List<long> Corporations) OwnerIds(List<(string Type, long Id)> owners) =>
        ([.. owners.Where(o => o.Type == "character").Select(o => o.Id)],
         [.. owners.Where(o => o.Type == "corporation").Select(o => o.Id)]);

    /// <summary>
    /// A WHERE condition matching any of <paramref name="owners"/>, for raw SQL. Only ever our own
    /// owner ids, written in as numbers; the two owner types are this class's own constants.
    /// </summary>
    private static string OwnersSql(List<(string Type, long Id)> owners)
    {
        var (characters, corporations) = OwnerIds(owners);
        var parts = new List<string>();
        if (characters.Count > 0)   parts.Add($"(\"OwnerType\" = 'character' AND \"OwnerId\" IN ({string.Join(",", characters)}))");
        if (corporations.Count > 0) parts.Add($"(\"OwnerType\" = 'corporation' AND \"OwnerId\" IN ({string.Join(",", corporations)}))");
        return parts.Count == 0 ? "FALSE" : string.Join(" OR ", parts);
    }

    private sealed class TxnSummary
    {
        public double SellTotal { get; set; }
        public int    SellCount { get; set; }
        public double BuyTotal  { get; set; }
        public int    BuyCount  { get; set; }
    }


    // ── Helpers ───────────────────────────────────────────────────────────────

    private void BuildPieCharts(List<WalletCategory> cats)
    {
        static ISeries Slice(WalletCategory c) =>
            new PieSeries<double>
            {
                Name                  = c.Name,
                Values                = [(double)c.Amount],
                Fill                  = new SolidColorPaint(c.Color),
                Stroke                = null,
                DataLabelsPaint       = null,
                AnimationsSpeed       = TimeSpan.Zero,
                EasingFunction        = null,
                ToolTipLabelFormatter = cp => $"{c.Name}: {FormatIsk((decimal)cp.Coordinate.PrimaryValue)}",
            };

        var inc = cats.Where(c => c.IsIncome).ToList();
        var exp = cats.Where(c => !c.IsIncome).ToList();

        IncomeSeries   = inc.Select(Slice).ToArray();
        ExpenseSeries  = exp.Select(Slice).ToArray();
        HasIncomeData  = inc.Count > 0;
        HasExpenseData = exp.Count > 0;

        var incomeTotal  = inc.Sum(c => c.Amount);
        var expenseTotal = exp.Sum(c => c.Amount);
        IncomeTotalText  = incomeTotal  > 0 ? FormatIsk(incomeTotal)  : "";
        ExpenseTotalText = expenseTotal > 0 ? FormatIsk(expenseTotal) : "";
    }

    private async Task EvaluateAlertsAsync(List<long> charIds)
    {
        var newAlerts = new List<AlertRowVm>();

        bool checkEmpty    = _alertSettings.SkillQueueEmpty;
        bool checkPaused   = _alertSettings.SkillQueuePaused;
        bool checkDays     = _alertSettings.SkillQueueEmptyInDays;
        bool checkSafety   = _alertSettings.AssetSafety;
        bool checkInactive = _alertSettings.InactiveStandingProjects;

        var characters = await Off(() => _db.Characters.AsNoTracking()
            .Where(c => charIds.Contains(c.Id))
            .ToListAsync());

        int warnDays   = (int)Math.Max(1, _alertSettings.SkillQueueEmptyDays);
        var warnCutoff = DateTimeOffset.UtcNow.AddDays(warnDays);
        var now        = DateTimeOffset.UtcNow;

        if (checkEmpty || checkPaused || checkDays)
        {
            // ⚠️ Same rule as the worklist's skill-queue tasks, and it has to stay the same:
            // two places disagreeing about whether a queue is a problem is worse than either
            // alone. Only an existing row saying false silences a character; no row means the
            // character has never been configured, not that it should be ignored.
            var muted = (await Off(() => _db.WorklistIndyChars.AsNoTracking()
                    .Where(c => !c.SkillQueue)
                    .Select(c => c.CharacterId)
                    .ToListAsync()))
                .ToHashSet();

            // Every character's queue in one query, grouped here. It was one query per
            // character, run sequentially, each with its own hop back to the UI thread — at 18
            // authenticated characters that was 18 round trips for what the database can answer
            // once. Ordering moves in-memory for the same reason.
            var queuesByChar = (await Off(() => _db.EsiSkillQueue.AsNoTracking()
                    .Where(q => charIds.Contains(q.CharacterId) && q.QueuePosition >= 0)
                    .ToListAsync()))
                .GroupBy(q => q.CharacterId)
                .ToDictionary(g => g.Key,
                              g => g.OrderByDescending(q => q.QueuePosition).ToList());

            foreach (var ch in characters)
            {
                if (muted.Contains(ch.Id)) continue;
                if (!queuesByChar.TryGetValue(ch.Id, out var queue)) queue = [];

                var skillsNavCommand = NavigateToCharacterSkills is not null
                    ? ReactiveCommand.Create(() => NavigateToCharacterSkills!(ch.Name))
                    : null;

                if (checkEmpty && queue.Count == 0)
                {
                    newAlerts.Add(new AlertRowVm
                    {
                        Message = string.Format(OverviewText.AlertSkillQueueEmpty, ch.Name),
                        NavigateCommand = skillsNavCommand,
                        Icon = await GetPortraitAsync(ch.Id)
                    });
                    continue;
                }

                if (checkPaused && queue.Count > 0)
                {
                    bool anyActive = queue.Any(q => q.FinishDate.HasValue && q.FinishDate.Value > now);
                    if (!anyActive)
                        newAlerts.Add(new AlertRowVm
                        {
                            Message = string.Format(OverviewText.AlertSkillQueuePaused, ch.Name),
                            NavigateCommand = skillsNavCommand,
                            Icon = await GetPortraitAsync(ch.Id)
                        });
                }

                if (checkDays && queue.Count > 0)
                {
                    var lastFinish = queue
                        .Where(q => q.FinishDate.HasValue)
                        .Select(q => q.FinishDate!.Value)
                        .DefaultIfEmpty()
                        .Max();

                    if (lastFinish != default && lastFinish <= warnCutoff)
                    {
                        var remaining = lastFinish - now;
                        string when = remaining.TotalDays >= 1
                            ? string.Format(OverviewText.DurationDaysHours, (int)remaining.TotalDays, remaining.Hours)
                            : string.Format(OverviewText.DurationHoursMinutes, remaining.Hours, remaining.Minutes);
                        newAlerts.Add(new AlertRowVm
                        {
                            Message = string.Format(OverviewText.AlertSkillQueueEnds, ch.Name, when, warnDays),
                            NavigateCommand = skillsNavCommand,
                            Icon = await GetPortraitAsync(ch.Id)
                        });
                    }
                }
            }
        }

        if (checkSafety)
        {
            var dismissedIds = await Off(() => _db.DismissedAlerts.AsNoTracking()
                .Where(d => charIds.Contains(d.CharacterId))
                .Select(d => d.NotificationId)
                .ToHashSetAsync());

            var safetyNotifs = (await Off(() => _db.EsiNotifications.AsNoTracking()
                .Where(n => charIds.Contains(n.CharacterId) &&
                            // "MovedToSafety", not "MovedIntoSafety". The latter is not a type ESI
                            // ever sends, so this alert matched nothing at all until it was fixed.
                            n.Type == AssetSafetyGenerator.SafetyNotification &&
                            !dismissedIds.Contains(n.NotificationId))
                .ToListAsync()))
                // Only while the items are still in safety. The delivery deadline is in the
                // notification body, and once it has passed the game has already moved them —
                // there is nothing left to decide, so it is history rather than an alert. Without
                // this the corrected type string surfaced every event since 2022 in one go.
                .Where(n => AssetSafetyGenerator.WindowEnd(n.Text) is { } end && end > now)
                .OrderBy(n => n.Timestamp)
                .ToList();

            var charMap = characters.ToDictionary(c => c.Id, c => c.Name);

            foreach (var notif in safetyNotifs)
            {
                var charName   = charMap.TryGetValue(notif.CharacterId, out var cn) ? cn : notif.CharacterId.ToString();
                var dateText   = notif.Timestamp.UtcDateTime.ToString("yyyy-MM-dd");
                var notifId    = notif.NotificationId;
                var charId     = notif.CharacterId;

                AlertRowVm? row = null;
                row = new AlertRowVm
                {
                    Message       = AssetSafetyGenerator.WindowEnd(notif.Text) is { } deadline
                        ? string.Format(OverviewText.AlertAssetSafetyDeadline, charName, dateText, deadline.ToLocalTime(), (int)(deadline - now).TotalDays)
                        : string.Format(OverviewText.AlertAssetSafety, charName, dateText),
                    IsDismissible = true,
                    DismissKey    = $"notif:{charId}:{notifId}",
                    DismissCommand = ReactiveCommand.CreateFromTask(async () =>
                    {
                        _dismissedDuringLoad.Add($"notif:{charId}:{notifId}");
                        await ExecuteAsync($"""
                            INSERT INTO "DismissedAlerts" ("CharacterId","NotificationId")
                            VALUES ({charId},{notifId}) ON CONFLICT DO NOTHING
                            """);

                        var toRemove = Alerts.FirstOrDefault(a => ReferenceEquals(a, row));
                        if (toRemove is not null)
                        {
                            Alerts.Remove(toRemove);
                            HasAlerts = Alerts.Count > 0;
                            this.RaisePropertyChanged(nameof(NoAlerts));
                        }
                    }),
                };
                newAlerts.Add(row);
            }
        }

        if (checkInactive && _corpActivity is not null)
        {
            // Scope to corps that actually have standing projects configured, not just
            // "personal" ones — the corp running standing projects may not be flagged personal.
            var standingCorpIds = await Off(() => _db.CorpStandingProjects.AsNoTracking()
                .Select(sp => sp.CorporationId)
                .Distinct()
                .ToListAsync());

            int inactiveCount = 0;
            foreach (var corpId in standingCorpIds)
                inactiveCount += await _corpActivity.CountInactiveStandingProjectsAsync(corpId);

            if (inactiveCount > 0)
                newAlerts.Add(new AlertRowVm
                {
                    Message = Counted(nameof(OverviewText.AlertInactiveProjectsOther), inactiveCount),
                    NavigateCommand = NavigateToStandingProjects is not null
                        ? ReactiveCommand.Create(NavigateToStandingProjects)
                        : null
                });
        }

        // Standing buy orders that are missing, nearly exhausted or nearly expired.
        if (_alertSettings.StandingBuyOrdersAttention && _standingBuyOrders is not null)
        {
            try
            {
                var sboRows = await _standingBuyOrders.BuildGridRowsAsync();

                var missing  = sboRows.Count(r => r.MatchStatus != "matched");
                var outbid   = sboRows.Count(r => r.MatchStatus == "matched" && r.IsOutbid);
                // Each order is reported once, under its most urgent reason, so the
                // numbers add up to the number of orders rather than double-counting.
                var low      = sboRows.Count(r => r.MatchStatus == "matched" && !r.IsOutbid && r.IsLow);
                var expiring = sboRows.Count(r => r.MatchStatus == "matched" && !r.IsOutbid && !r.IsLow && r.IsExpiringSoon);

                // Broken out rather than a single total: "3 need attention" doesn't say
                // whether to place an order, raise a price, top one up or renew one, and
                // those are different jobs.
                var reasons = new List<string>();
                if (missing > 0)  reasons.Add(Counted(nameof(OverviewText.SboMissingOther),          missing));
                if (outbid > 0)   reasons.Add(Counted(nameof(OverviewText.SboOutbidOther),           outbid));
                if (low > 0)      reasons.Add(Counted(nameof(OverviewText.SboNearlyBoughtOutOther),  low));
                if (expiring > 0) reasons.Add(Counted(nameof(OverviewText.SboCloseToExpiryOther),    expiring));

                if (reasons.Count > 0)
                    newAlerts.Add(new AlertRowVm
                    {
                        Message = string.Format(OverviewText.AlertStandingBuyOrders, string.Join(CommonText.ListSeparator, reasons)),
                        NavigateCommand = NavigateToStandingBuyOrders is not null
                            ? ReactiveCommand.Create(NavigateToStandingBuyOrders)
                            : null
                    });
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "StandingBuyOrderAlert", ex); }
        }

        // Running jobs in a facility with no rig bonus for them. Active only — a
        // finished job cannot be moved, so flagging it is noise rather than a task.
        if (_alertSettings.UnriggedIndustryJobs && _indyFacilityCheck is not null)
        {
            try
            {
                var unrigged = await _indyFacilityCheck.CountUnriggedRunningAsync();
                if (unrigged > 0)
                    newAlerts.Add(new AlertRowVm
                    {
                        Message = Counted(nameof(OverviewText.AlertUnriggedJobsOther), unrigged),
                        NavigateCommand = NavigateToIndustryJobs is not null
                            ? ReactiveCommand.Create(NavigateToIndustryJobs)
                            : null
                    });
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "UnriggedJobAlert", ex); }
        }

        // Jobs finished and waiting to be delivered — the output is sitting there and the slot
        // is held until someone collects. ESI marks a finished job "ready" only sometimes; more
        // often it stays "active" past its end date, so both are counted. The date test is done
        // here: a DateTimeOffset in a LINQ Where does not translate on SQLite.
        if (_alertSettings.IndustryJobsReady)
        {
            try
            {
                var utcNow = DateTimeOffset.UtcNow;
                var ready  = (await Off(() => _db.EsiIndustryJobs.AsNoTracking()
                        .Where(j => j.Status == "ready" || j.Status == "active")
                        .Select(j => new { j.Status, j.EndDate })
                        .ToListAsync()))
                    .Count(j => j.Status == "ready" || j.EndDate <= utcNow);

                if (ready > 0)
                    newAlerts.Add(new AlertRowVm
                    {
                        Message = Counted(nameof(OverviewText.AlertJobsReadyOther), ready),
                        NavigateCommand = NavigateToIndustryJobs is not null
                            ? ReactiveCommand.Create(NavigateToIndustryJobs)
                            : null
                    });
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "IndustryJobsReadyAlert", ex); }
        }

        // Contracts on the user's side of the table: the active ones assigned to a character or
        // personal corporation, which are waiting on them; and, of those and the ones they
        // issued, any in the last 15% of its life. Expiry is judged here rather than in SQL: a
        // DateTimeOffset in a LINQ Where does not translate on SQLite, and the set is small.
        if (_alertSettings.OutstandingContracts || _alertSettings.ExpiringContracts)
        {
            try
            {
                var utcNow = DateTimeOffset.UtcNow;
                var mine   = (await Off(() => _db.Characters.AsNoTracking().Select(c => c.Id).ToListAsync()))
                    .Concat(await Off(() => _db.Corporations.AsNoTracking().Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync()))
                    .ToHashSet();
                var active = (await Off(() => _db.EsiContracts.AsNoTracking()
                        .Where(c => c.Status == "outstanding" && (c.OwnerType == "character" || c.OwnerType == "corporation"))
                        .Select(c => new { c.ContractId, c.IssuerId, c.IssuerCorporationId, c.ForCorporation, c.AssigneeId, c.DateIssued, c.DateExpired })
                        .ToListAsync()))
                    .Where(c => c.DateExpired is null || c.DateExpired > utcNow)
                    .GroupBy(c => c.ContractId).Select(g => g.First())   // every party that sees one stores a copy
                    .ToList();

                if (_alertSettings.OutstandingContracts)
                {
                    var toMe = active.Count(c => c.AssigneeId is { } a && mine.Contains(a));
                    if (toMe > 0)
                        newAlerts.Add(new AlertRowVm
                        {
                            Message = Counted(nameof(OverviewText.AlertContractsToYouOther), toMe),
                            NavigateCommand = NavigateToActiveContracts is not null ? ReactiveCommand.Create(NavigateToActiveContracts) : null,
                        });
                }

                if (_alertSettings.ExpiringContracts)
                {
                    var expiring = active.Count(c =>
                    {
                        if (c.DateExpired is not { } exp) return false;
                        var from = c.ForCorporation ? c.IssuerCorporationId : c.IssuerId;
                        var ours = mine.Contains(from) || (c.AssigneeId is { } a && mine.Contains(a));
                        if (!ours) return false;
                        var life = exp - c.DateIssued;
                        return life > TimeSpan.Zero && utcNow >= exp - TimeSpan.FromTicks((long)(life.Ticks * 0.15));
                    });
                    if (expiring > 0)
                        newAlerts.Add(new AlertRowVm
                        {
                            Message = Counted(nameof(OverviewText.AlertContractsExpiringOther), expiring),
                            NavigateCommand = NavigateToActiveContracts is not null ? ReactiveCommand.Create(NavigateToActiveContracts) : null,
                        });
                }
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "ContractAlerts", ex); }
        }

        // Unread EVE mail, each MAIL once: a corp or alliance mail reaches every one of the
        // user's characters in it under one mail id, and counting each copy put twenty in the
        // alert for one message. The Eve Mail tool lists it once and marks it read everywhere
        // when opened. Only characters still here: a removed character's headers may linger
        // until the next cleanup.
        if (_alertSettings.UnreadMail)
        {
            try
            {
                var unread = await Off(() => _db.EsiMailHeaders.AsNoTracking()
                    .Where(m => !m.IsRead && _db.Characters.Any(c => c.Id == m.CharacterId))
                    .Select(m => m.MailId).Distinct()
                    .CountAsync());
                if (unread > 0)
                    newAlerts.Add(new AlertRowVm
                    {
                        Message = Counted(nameof(OverviewText.AlertUnreadMailOther), unread),
                        NavigateCommand = NavigateToEveMail is not null ? ReactiveCommand.Create(NavigateToEveMail) : null,
                    });
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "UnreadMailAlert", ex); }
        }

        // Direct messages waiting to be read, from every service. Opening the conversation is what clears this.
        try
        {
            var jabber = await Off(() => _db.JabberMessages.AsNoTracking().CountAsync(m => !m.IsRead && m.IsAlert && !m.IsRoom));
            var mumble = await Off(() => _db.MumbleDirectMessages.AsNoTracking().CountAsync(m => !m.IsRead && m.IsAlert));
            if (jabber + mumble > 0)
                newAlerts.Add(new AlertRowVm
                {
                    Message = Counted(nameof(OverviewText.AlertUnreadDirectOther), jabber + mumble),
                    NavigateCommand = NavigateToMessages is not null ? ReactiveCommand.Create(NavigateToMessages) : null,
                });
        }
        catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "UnreadDirectAlert", ex); }

        // Jabber rooms that named this person. Opening the room is what clears this.
        try
        {
            var waiting = await Off(() => _db.JabberMessages.AsNoTracking().CountAsync(m => !m.IsRead && m.IsAlert && m.IsRoom));
            if (waiting > 0)
                newAlerts.Add(new AlertRowVm
                {
                    Message = Counted(nameof(OverviewText.AlertUnreadJabberOther), waiting),
                    NavigateCommand = NavigateToGroupChat is not null ? ReactiveCommand.Create(NavigateToGroupChat) : null,
                });
        }
        catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "UnreadJabberAlert", ex); }

        // Structures — fuel, attacks and fit — for the corporations with structure alerts on.
        // An attack is dismissed like an asset safety alert: every copy of it, for good.
        if (_dbFactory is { } factory
            && (_alertSettings.StructureFuel || _alertSettings.StructureAttacked || _alertSettings.StructureFitMissing
                || _alertSettings.StructureFitWrong || _alertSettings.StructureAmmoLow || _alertSettings.StructureFightersLow))
        {
            try
            {
                var settings = new AlertSettings
                {
                    StructureFuel        = _alertSettings.StructureFuel,
                    StructureFuelDays    = (int)Math.Max(1, _alertSettings.StructureFuelDays),
                    StructureAttacked    = _alertSettings.StructureAttacked,
                    StructureFitMissing  = _alertSettings.StructureFitMissing,
                    StructureFitWrong    = _alertSettings.StructureFitWrong,
                    StructureAmmoLow     = _alertSettings.StructureAmmoLow,
                    StructureAmmoPct     = (int)_alertSettings.StructureAmmoPct,
                    StructureFightersLow = _alertSettings.StructureFightersLow,
                    StructureFightersPct = (int)_alertSettings.StructureFightersPct,
                };
                foreach (var a in await Off(() => CorpStructureAlerts.EvaluateAsync(factory, settings)))
                    newAlerts.Add(StructureAlertRow(a));
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "StructureAlerts", ex); }
        }

        // Mercenary dens — anarchy, attacks and new operations — on the user's characters' own dens.
        if (_dbFactory is { } denFactory
            && (_alertSettings.DenAnarchy || _alertSettings.DenAttacked || _alertSettings.DenNewMto))
        {
            try
            {
                var settings = new AlertSettings
                {
                    DenAnarchy      = _alertSettings.DenAnarchy,
                    DenAnarchyLevel = (int)Math.Clamp(_alertSettings.DenAnarchyLevel, 0, 4),
                    DenAttacked     = _alertSettings.DenAttacked,
                    DenNewMto       = _alertSettings.DenNewMto,
                };
                foreach (var a in await Off(() => MercenaryDenAlerts.EvaluateAsync(denFactory, settings)))
                    newAlerts.Add(DenAlertRow(a));
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "DenAlerts", ex); }
        }

        // Planetary Industry: only the characters that do PI (PiService returns no one else).
        // One row per kind of trouble: named and opening the colony when it is one colony, counted
        // and opening the tool's list when there are several — twenty-two colonies left alone for
        // a month should be one line, not forty-four.
        if (Pi is { } pi && (_alertSettings.PiExtractors || _alertSettings.PiStorage || _alertSettings.PiInputs
                             || _alertSettings.PiFreeSlots))
        {
            try
            {
                var wantSlots = _alertSettings.PiFreeSlots;
                var t         = pi.Settings.Thresholds;
                var colonies  = await Off(() => pi.ColoniesAsync(DateTimeOffset.UtcNow));
                var piChars   = wantSlots ? await Off(() => pi.CharactersAsync()) : [];
                var judged    = colonies
                    .Select(c => (C: c, A: PiColonyAttention.For(c.Forecast, t)))
                    .OrderBy(x => x.A.NextActionAt ?? DateTimeOffset.MaxValue)
                    .ToList();

                async Task Add(List<(PiColonyStatus C, PiColonyAttention A)> hits,
                               Func<PiColonyStatus, PiColonyAttention, string> one, string manyFamily)
                {
                    if (hits.Count == 0) return;
                    if (hits.Count == 1)
                    {
                        var (c, a) = hits[0];
                        newAlerts.Add(new AlertRowVm
                        {
                            Message         = one(c, a),
                            NavigateCommand = NavigateToPi is not null
                                ? ReactiveCommand.Create(() => NavigateToPi!(c.CharacterId, c.PlanetId)) : null,
                            Icon            = await GetPortraitAsync(c.CharacterId),
                        });
                        return;
                    }
                    newAlerts.Add(new AlertRowVm
                    {
                        Message         = Counted(manyFamily, hits.Count),
                        NavigateCommand = NavigateToPi is not null
                            ? ReactiveCommand.Create(() => NavigateToPi!(null, null)) : null,
                    });
                }

                if (_alertSettings.PiExtractors)
                    await Add(judged.Where(x => x.A.ExtractorsStopped || x.A.ExtractorsStopping).ToList(),
                        (c, a) => a.ExtractorsStopped
                            ? string.Format(OverviewText.AlertPiExtractorsStopped, c.CharacterName, PiNames.Planet(c))
                            : string.Format(OverviewText.AlertPiExtractorsStopping, c.CharacterName, PiNames.Planet(c),
                                            PiFormat.Duration(a.ExtractorsStopAt!.Value - a.Now)),
                        nameof(OverviewText.AlertPiExtractorsManyOther));

                if (_alertSettings.PiStorage)
                    await Add(judged.Where(x => x.A.StorageFull || x.A.StorageFilling).ToList(),
                        (c, a) => a.StorageFull
                            ? string.Format(OverviewText.AlertPiStorageFull, c.CharacterName, PiNames.Planet(c))
                            : string.Format(OverviewText.AlertPiStorageFilling, c.CharacterName, PiNames.Planet(c),
                                            PiFormat.Duration(a.StorageFullAt!.Value - a.Now)),
                        nameof(OverviewText.AlertPiStorageManyOther));

                if (_alertSettings.PiInputs)
                    await Add(judged.Where(x => x.C.Forecast.Kind == PiColonyKind.Factory && (x.A.InputsOut || x.A.InputsLow)).ToList(),
                        (c, a) => a.InputsOut
                            ? string.Format(OverviewText.AlertPiInputsOut, c.CharacterName, PiNames.Planet(c))
                            : string.Format(OverviewText.AlertPiInputsLow, c.CharacterName, PiNames.Planet(c),
                                            PiFormat.Duration(a.InputsRunOutAt!.Value - a.Now)),
                        nameof(OverviewText.AlertPiInputsManyOther));

                if (wantSlots)
                {
                    var free = piChars.Where(c => c.ColoniesFree > 0).ToList();
                    if (free.Count == 1)
                        newAlerts.Add(new AlertRowVm
                        {
                            Message = Plurals.Format(OverviewText.ResourceManager, nameof(OverviewText.AlertPiFreeSlotsOther),
                                                     free[0].ColoniesFree, free[0].Name),
                            NavigateCommand = NavigateToPiCharacters is not null ? ReactiveCommand.Create(NavigateToPiCharacters) : null,
                            Icon = await GetPortraitAsync(free[0].CharacterId),
                        });
                    else if (free.Count > 1)
                        newAlerts.Add(new AlertRowVm
                        {
                            Message = Counted(nameof(OverviewText.AlertPiFreeSlotsCharsOther), free.Count),
                            NavigateCommand = NavigateToPiCharacters is not null ? ReactiveCommand.Create(NavigateToPiCharacters) : null,
                        });
                }
            }
            catch (Exception ex) { _errorLogger.Log("OverviewViewModel", "PiAlerts", ex); }
        }

        // Alerts raised by the user's own alarms. Listed first and unconditionally: unlike the
        // checks above there is nothing to enable, because the user asked for each of these
        // explicitly when they built the alarm.
        var alarmAlerts = await Off(() => _db.AlarmAlerts.AsNoTracking()
            .Where(a => !a.Dismissed)
            .OrderByDescending(a => a.Id)
            .Take(50)
            .ToListAsync());

        var alarmRows = new List<AlertRowVm>();
        foreach (var alert in alarmAlerts)
        {
            var alertId = alert.Id;
            var text    = string.IsNullOrWhiteSpace(alert.Body)
                ? alert.Title
                : $"{alert.Title} — {alert.Body}";

            AlertRowVm? row = null;
            row = new AlertRowVm
            {
                Message       = text,
                IsDismissible = true,
                DismissKey    = $"alarm:{alertId}",
                DismissCommand = ReactiveCommand.CreateFromTask(async () =>
                {
                    _dismissedDuringLoad.Add($"alarm:{alertId}");
                    await ExecuteAsync($"""
                        UPDATE "AlarmAlerts" SET "Dismissed" = TRUE, "DismissedAt" = {DateTimeOffset.UtcNow}
                        WHERE "Id" = {alertId}
                        """);

                    var toRemove = Alerts.FirstOrDefault(a => ReferenceEquals(a, row));
                    if (toRemove is not null)
                    {
                        Alerts.Remove(toRemove);
                        HasAlerts = Alerts.Count > 0;
                        this.RaisePropertyChanged(nameof(NoAlerts));
                    }
                }),
            };
            alarmRows.Add(row);
        }

        // Inserted as a block so the newest alarm alert stays at the top of the box.
        newAlerts.InsertRange(0, alarmRows);

        // ⚠️ Anything dismissed while this load was under way is left out, even though its row was
        // read as open before the click: a refresh that began before a dismissal must not bring
        // the alert back for the minute until the next one.
        Alerts.Clear();
        foreach (var a in newAlerts)
            if (a.DismissKey is null || !_dismissedDuringLoad.Contains(a.DismissKey)) Alerts.Add(a);
        HasAlerts = Alerts.Count > 0;
        this.RaisePropertyChanged(nameof(NoAlerts));
    }


    /// <summary>A structure alert's row: opening Corp Structures on its corporation (and the
    /// structure, when it names one), and dismissible when it is an attack.</summary>
    private AlertRowVm StructureAlertRow(CorpStructureAlert a)
    {
        var open = NavigateToCorpStructures is { } nav
            ? ReactiveCommand.Create(() => nav(a.CorporationId, a.StructureId)) : null;
        if (a.Notifications.Count == 0)
            return new AlertRowVm { Message = a.Message, NavigateCommand = open };

        var key = $"structure:{string.Join(",", a.Notifications.Select(n => $"{n.CharacterId}:{n.NotificationId}"))}";
        AlertRowVm? row = null;
        row = new AlertRowVm
        {
            Message         = a.Message,
            NavigateCommand = open,
            IsDismissible   = true,
            DismissKey      = key,
            DismissCommand  = ReactiveCommand.CreateFromTask(async () =>
            {
                _dismissedDuringLoad.Add(key);
                foreach (var (charId, notifId) in a.Notifications)
                    await ExecuteAsync($"""
                        INSERT INTO "DismissedAlerts" ("CharacterId","NotificationId")
                        VALUES ({charId},{notifId}) ON CONFLICT DO NOTHING
                        """);
                if (Alerts.FirstOrDefault(x => ReferenceEquals(x, row)) is { } toRemove)
                {
                    Alerts.Remove(toRemove);
                    HasAlerts = Alerts.Count > 0;
                    this.RaisePropertyChanged(nameof(NoAlerts));
                }
            }),
        };
        return row;
    }

    /// <summary>A mercenary den alert's row: opening Mercenary Dens on the den, and dismissible
    /// when it stands for notifications (an attack, a new operation).</summary>
    private AlertRowVm DenAlertRow(MercenaryDenAlert a)
    {
        var open = NavigateToMercenaryDens is { } nav ? ReactiveCommand.Create(() => nav(a.DenId)) : null;
        if (a.Notifications.Count == 0)
            return new AlertRowVm { Message = a.Message, NavigateCommand = open };

        var key = $"den:{string.Join(",", a.Notifications.Select(n => $"{n.CharacterId}:{n.NotificationId}"))}";
        AlertRowVm? row = null;
        row = new AlertRowVm
        {
            Message         = a.Message,
            NavigateCommand = open,
            IsDismissible   = true,
            DismissKey      = key,
            DismissCommand  = ReactiveCommand.CreateFromTask(async () =>
            {
                _dismissedDuringLoad.Add(key);
                foreach (var (charId, notifId) in a.Notifications)
                    await ExecuteAsync($"""
                        INSERT INTO "DismissedAlerts" ("CharacterId","NotificationId")
                        VALUES ({charId},{notifId}) ON CONFLICT DO NOTHING
                        """);
                if (Alerts.FirstOrDefault(x => ReferenceEquals(x, row)) is { } toRemove)
                {
                    Alerts.Remove(toRemove);
                    HasAlerts = Alerts.Count > 0;
                    this.RaisePropertyChanged(nameof(NoAlerts));
                }
            }),
        };
        return row;
    }

    private void ResetAllMetrics()
    {
        MktSellCount = MktSellIsk = MktBuyCount = MktBuyIsk = "—";
        CompletedJobCount = ShipKillCount = ShipLossCount = "—";
        SellOrderCount = SellOrderIsk = BuyOrderCount = BuyOrderIsk = "—";
        CtrActiveCount = ActiveJobCount = "—";
        IncomeTotalText = ExpenseTotalText = "";
        IncomeSeries = []; ExpenseSeries = [];
        HasIncomeData = HasExpenseData = false;
        Alerts.Clear(); HasAlerts = false;
        this.RaisePropertyChanged(nameof(NoAlerts));
        NewsItems.Clear(); HasNews = false;
        this.RaisePropertyChanged(nameof(NoNews));
    }

    /// <summary>A counted phrase, in the form <paramref name="n"/> needs. The family is named by
    /// its Other entry, as <see cref="Plurals"/> names them.</summary>
    private static string Counted(string family, long n) => Plurals.Format(OverviewText.ResourceManager, family, n);

    private static string FormatIsk(decimal v) => v switch
    {
        >= 1_000_000_000m => $"{v / 1_000_000_000m:N2}B",
        >= 1_000_000m     => $"{v / 1_000_000m:N2}M",
        >= 1_000m         => $"{v / 1_000m:N1}K",
        _                 => $"{v:N0}",
    };
}
