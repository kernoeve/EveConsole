using System.Collections.ObjectModel;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>
/// The Income &amp; Expense tool: one owner or all of them, over a date range, as a summary (the
/// categories and the daily chart) and as the journal entries themselves — income on one tab,
/// expense on another.
///
/// <para>⚠️ Not the Overview's Income &amp; Expense section, which follows the Overview's period
/// and has no owner picker. That keeps its own <see cref="IncomeExpenseViewModel"/>; this one
/// holds a second, scoped one as its Summary, so choosing an owner here never changes the
/// Overview.</para>
///
/// <para>The entries leave out exactly what the summary does — ISK moved between the player's own
/// wallets (see <see cref="WalletJournalTotals"/>) — so a tab's total is the summary's figure.</para>
/// </summary>
public sealed class IncomeExpenseToolViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();

    /// <summary>A copy of the tool closed: its summary's clock stops too.</summary>
    public void Dispose()
    {
        _life.Dispose();
        Summary.Dispose();
    }

    private readonly OwnerDirectory _owners;
    private readonly AppErrorLogger _errorLogger;

    public IncomeExpenseViewModel Summary { get; }
    public IncomeExpenseJournalVm Income  { get; }
    public IncomeExpenseJournalVm Expense { get; }

    /// <summary>All characters and personal corporations together, then each on its own.</summary>
    public ObservableCollection<WalletOwnerOption> Owners { get; } = [];

    private WalletOwnerOption? _selectedOwner;
    public WalletOwnerOption? SelectedOwner
    {
        get => _selectedOwner;
        set
        {
            // A refilled or detaching ComboBox sets null; that is not a choice.
            if (value is null || ReferenceEquals(value, _selectedOwner)) return;
            this.RaiseAndSetIfChanged(ref _selectedOwner, value);
            Reload();
        }
    }

    private DateTime? _fromDate = AppClock.UtcDateTime.Date.AddDays(-DefaultDays);
    /// <summary>The first day, inclusive, in EVE time. Cleared, the range has no start.</summary>
    public DateTime? FromDate
    {
        get => _fromDate;
        set { if (value == _fromDate) return; this.RaiseAndSetIfChanged(ref _fromDate, value); Reload(); }
    }

    private DateTime? _thruDate = AppClock.UtcDateTime.Date;
    /// <summary>The last day, inclusive, in EVE time. Cleared, the range runs to now.</summary>
    public DateTime? ThruDate
    {
        get => _thruDate;
        set { if (value == _thruDate) return; this.RaiseAndSetIfChanged(ref _thruDate, value); Reload(); }
    }

    /// <summary>How far back the range starts when the tool opens.</summary>
    public const int DefaultDays = 30;

    /// <summary>What the current choices ask for, as the grids query it.</summary>
    internal IncomeExpenseScope? Scope { get; private set; }

    private bool _initialized;

    public IncomeExpenseToolViewModel(WalletLedger ledger, OwnerDirectory owners, AppErrorLogger errorLogger)
    {
        _owners      = owners;
        _errorLogger = errorLogger;
        Summary = new IncomeExpenseViewModel(ledger, errorLogger, scoped: true);
        Income  = new IncomeExpenseJournalVm(this, ledger, errorLogger, income: true);
        Expense = new IncomeExpenseJournalVm(this, ledger, errorLogger, income: false);

        _life.OnChanged(DataArea.Owners, () => _ = LoadOwnersAsync());
        _ = LoadOwnersAsync();
    }

    private async Task LoadOwnersAsync()
    {
        try
        {
            var chars = (await _owners.CharactersAsync()).Where(c => c.SignedIn);
            var corps = (await _owners.CorporationsAsync()).Where(c => c.IsPersonal);

            var options = new List<WalletOwnerOption> { new(FinanceText.OwnerAllCharsCorps, null, null, false) };
            options.AddRange(chars.Select(c => new WalletOwnerOption(c.Name, c.Id, "character", false)));
            options.AddRange(corps.Select(c => new WalletOwnerOption($"{c.Name} [{c.Ticker}]", c.Id, "corporation", true)));
            ListSync.Sync(Owners, options, o => (o.OwnerType, o.OwnerId));

            // Everybody at first; afterwards the user's choice, unless what they chose has gone.
            if (_selectedOwner is null || !Owners.Contains(_selectedOwner))
            {
                _selectedOwner = Owners[0];
                this.RaisePropertyChanged(nameof(SelectedOwner));
            }
        }
        catch (Exception ex)
        {
            _errorLogger.Log("IncomeExpenseToolViewModel", "LoadOwnersAsync", ex);
        }

        _initialized = true;
        Reload();
    }

    /// <summary>A day picked in the calendar, as the start of that day in EVE time.</summary>
    private static DateTimeOffset UtcMidnight(DateTime d) => new(d.Year, d.Month, d.Day, 0, 0, 0, TimeSpan.Zero);

    private void Reload()
    {
        if (!_initialized) return;
        var owner = _selectedOwner is { OwnerId: { } id, OwnerType: { } type } ? (type, id) : ((string, long)?)null;
        var from  = _fromDate is { } f ? UtcMidnight(f) : (DateTimeOffset?)null;
        var until = _thruDate is { } t ? UtcMidnight(t.AddDays(1)) : (DateTimeOffset?)null;
        Scope = new IncomeExpenseScope(owner, from, until);

        Summary.SetScope(owner, from, until);
        Income.Reload();
        Expense.Reload();
    }
}

/// <summary>One owner or all of them, from a moment (inclusive) up to another (exclusive).</summary>
internal sealed record IncomeExpenseScope((string OwnerType, long OwnerId)? Owner, DateTimeOffset? From, DateTimeOffset? Until);

/// <summary>
/// One tab of the tool's entries: the income (amounts above zero) or the expense (below), paged at
/// the database. A month on a busy corporation is a hundred thousand rows; only a page is ever
/// read into the grid.
/// </summary>
public sealed class IncomeExpenseJournalVm : ReactiveObject
{
    private readonly IncomeExpenseToolViewModel      _tool;
    private readonly WalletLedger                    _ledger;
    private readonly AppErrorLogger                  _errorLogger;
    private readonly bool                            _income;

    public GridPager Pager { get; }

    private IReadOnlyList<WalletJournalRowVm> _rows = [];
    /// <summary>The page on show, assigned whole: one change, not one per row.</summary>
    public IReadOnlyList<WalletJournalRowVm> Rows { get => _rows; private set => this.RaiseAndSetIfChanged(ref _rows, value); }

    /// <summary>Largest means the most ISK either way: an expense's amount is negative, so the
    /// order is by its size, not its sign.</summary>
    public IReadOnlyList<GridSortOption> SortOptions { get; } =
    [
        new(FinanceText.SortDateNewest,    "\"Date\" DESC"),
        new(FinanceText.SortDateOldest,    "\"Date\" ASC"),
        new(FinanceText.SortAmountHighLow, "ABS(CAST(\"Amount\" AS DOUBLE PRECISION)) DESC"),
        new(FinanceText.SortAmountLowHigh, "ABS(CAST(\"Amount\" AS DOUBLE PRECISION)) ASC"),
    ];

    private GridSortOption _selectedSort;
    public GridSortOption SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedSort)) return;
            this.RaiseAndSetIfChanged(ref _selectedSort, value);
            Reload();
        }
    }

    private string _totalText = "";
    /// <summary>"1,234 entries · 5.67B ISK": every entry in range, not only the page.</summary>
    public string TotalText { get => _totalText; private set => this.RaiseAndSetIfChanged(ref _totalText, value); }

    /// <summary>The figure itself, for checking against the summary.</summary>
    public decimal Total { get; private set; }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    internal IncomeExpenseJournalVm(IncomeExpenseToolViewModel tool, WalletLedger ledger,
                                    AppErrorLogger errorLogger, bool income)
    {
        _tool        = tool;
        _ledger      = ledger;
        _errorLogger = errorLogger;
        _income      = income;
        _selectedSort = SortOptions[0];
        Pager = new GridPager(LoadPageAsync);
    }

    public void Reload() { Pager.Reset(); _ = LoadPageAsync(); }

    // ⚠️ The newest request wins: a page that comes back after the scope moved on is dropped.
    private int _generation;

    private async Task LoadPageAsync()
    {
        if (_tool.Scope is not { } scope) return;
        var gen = ++_generation;
        var sort = _selectedSort.Sql;
        IsLoading = true;
        try
        {
            var at   = Pager.CurrentPage;
            var page = await Task.Run(() => _ledger.FlowPageAsync(scope.Owner, scope.From, scope.Until, _income, sort, at, GridPager.PageSize));
            if (gen != _generation) return;

            Pager.TotalCount = page.Total;
            Pager.ClampToRange();
            Rows  = page.Entries.Select(e => new WalletJournalRowVm(e, page.OwnerNames, page.Divisions)).ToList();
            Total = Math.Abs(page.Sum);
            TotalText = Plurals.Format(FinanceText.ResourceManager, nameof(FinanceText.JournalEntriesTotalOther), page.Total,
                                       MarketFmt.Isk((double)Total));
        }
        catch (Exception ex)
        {
            _errorLogger.Log("IncomeExpenseToolViewModel", _income ? "income entries" : "expense entries", ex);
            TotalText = AppErrorLogger.Line("Error loading the journal", ex);
        }
        finally { if (gen == _generation) IsLoading = false; }
    }
}
