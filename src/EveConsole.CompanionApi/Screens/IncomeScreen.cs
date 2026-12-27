using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What came in and what went out over a week, a month, three or a year, by day and by what it was for.</summary>
public sealed class IncomeScreen(WalletLedger ledger) : ICompanionScreen
{
    public string Id   => "income";
    public string Name => ShellText.NavIncomeExpense;
    public string Icon => "bars";
    public string Heading => ShellText.NavGroupFinance;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var days    = Say.Days(ask.Show);
        var flows   = await ledger.FlowsAsync(null, AppClock.UtcNow.AddDays(-days), null, ct).ConfigureAwait(false);
        var kinds   = WalletCategorizer.CategorizeDetailed(flows.ByType);
        var income  = kinds.Where(k => k.IsIncome).Sum(k => k.Amount);
        var expense = kinds.Where(k => !k.IsIncome).Sum(k => k.Amount);
        return new(AppClock.UtcNow, flows.ByDay.Count == 0 ? [] : Say.Filled(
        [
            new("", [new(FinanceText.SeriesIncome, Value: IskText.Short(income)), new(FinanceText.SeriesExpense, Value: IskText.Short(expense)), new(FinanceText.SeriesCashflow, Value: IskText.Short(income - expense), Tone: income < expense ? "bad" : "good")], "figures"),
            new("", [], Chart: Chart(flows.ByDay, days)),
            Kinds(FinanceText.TabIncome, kinds, true, income), Kinds(FinanceText.TabExpense, kinds, false, expense),
        ]), Show: ask.Show ?? Say.MonthId, Choices: Say.Periods, Empty: flows.Owners == 0 ? FinanceText.NoCharacters : PhoneText.WalletNone);
    }

    private static ScreenSection Kinds(string title, IReadOnlyList<WalletCategory> all, bool income, decimal sum) =>
        Say.Facts(title, [.. all.Where(k => k.IsIncome == income && k.Amount > 0).OrderByDescending(k => k.Amount).Select(k => (k.Name, (string?)$"{IskText.Short(k.Amount)} · {k.Amount / sum:P0}"))]);

    /// <summary>By day for a week or a month, by week for longer.</summary>
    private static ScreenChart Chart(Dictionary<string, (decimal Income, decimal Expense)> byDay, int days)
    {
        var step  = days > 31 ? 7 : 1;
        var first = AppClock.UtcNow.UtcDateTime.Date.AddDays(1 - days);
        var parts = Enumerable.Range(0, (days + step - 1) / step).Select(i => first.AddDays(i * step)).ToList();
        double? Sum(DateTime from, Func<(decimal Income, decimal Expense), decimal> of) =>
            (double)Enumerable.Range(0, step).Sum(i => byDay.TryGetValue(from.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), out var day) ? of(day) : 0);
        return new([.. parts.Select(p => new DateTimeOffset(p, TimeSpan.Zero))],
        [
            new(FinanceText.SeriesIncome, [.. parts.Select(p => Sum(p, d => d.Income))]), new(FinanceText.SeriesExpense, [.. parts.Select(p => Sum(p, d => d.Expense))]),
        ]);
    }
}
