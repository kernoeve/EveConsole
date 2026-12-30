using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>What an alert counts, where a tool can list exactly that.</summary>
public enum AlertSubject { None, JobsReady, JobsUnrigged, StandingBuyOrders, ContractsToYou, ContractsExpiring }

/// <summary>The rows an alert is about, and the alert in the interface's language; no words when there are none.</summary>
/// <param name="Ids">Job ids, contract ids or the ids of standing buy orders, by the subject.</param>
public sealed record AlertFinding(AlertSubject Subject, IReadOnlySet<long> Ids, string Message);

/// <summary>
/// The rows behind the Overview's counted alerts. ⚠️ The Overview counts these and the tools list them, so an alert that says
/// three opens a list of three: a rule changed here changes both.
/// </summary>
public sealed class AlertRows(OverviewData data, IndyFacilityCheckService facilities, StandingBuyOrderService standingBuyOrders)
{
    public async Task<AlertFinding> FindAsync(AlertSubject subject, CancellationToken ct = default) => subject switch
    {
        AlertSubject.JobsReady         => Counted(subject, (await data.JobsReadyAsync(ct).ConfigureAwait(false)).Select(id => (long)id), nameof(OverviewText.AlertJobsReadyOther)),
        AlertSubject.JobsUnrigged      => Counted(subject, (await facilities.UnriggedRunningAsync(ct).ConfigureAwait(false)).Select(id => (long)id), nameof(OverviewText.AlertUnriggedJobsOther)),
        AlertSubject.StandingBuyOrders => StandingBuyOrders(await standingBuyOrders.BuildGridRowsAsync(ct).ConfigureAwait(false)),
        AlertSubject.ContractsToYou or AlertSubject.ContractsExpiring => await ContractsAsync(subject, ct).ConfigureAwait(false),
        _ => new(subject, new HashSet<long>(), ""),
    };

    /// <summary>Of standing buy orders already read, those that are missing, outbid, nearly bought out or close to expiry.</summary>
    public static AlertFinding StandingBuyOrders(IReadOnlyCollection<StandingBuyOrderRow> rows)
    {
        // Each order is reported once, under its most urgent reason, so the numbers add up to the number of orders. Broken
        // out rather than a single total: "3 need attention" doesn't say whether to place an order, raise a price, top one
        // up or renew one, and those are different jobs.
        var ids     = new HashSet<long>();
        var reasons = new List<string>();
        foreach (var (family, wants) in StandingReasons)
        {
            var found = rows.Where(r => wants(r) && ids.Add(r.DbId)).Count();
            if (found > 0) reasons.Add(Plurals.Format(OverviewText.ResourceManager, family, found));
        }
        return new(AlertSubject.StandingBuyOrders, ids,
            reasons.Count == 0 ? "" : string.Format(OverviewText.AlertStandingBuyOrders, string.Join(CommonText.ListSeparator, reasons)));
    }

    /// <summary>The most urgent first.</summary>
    private static readonly (string Family, Func<StandingBuyOrderRow, bool> Wants)[] StandingReasons =
    [
        (nameof(OverviewText.SboMissingOther),         r => r.MatchStatus != "matched"),
        (nameof(OverviewText.SboOutbidOther),          r => r.IsOutbid),
        (nameof(OverviewText.SboNearlyBoughtOutOther), r => r.IsLow),
        (nameof(OverviewText.SboCloseToExpiryOther),   r => r.IsExpiringSoon),
    ];

    /// <summary>
    /// Contracts on the user's side of the table: the active ones assigned to a character or personal corporation, which are
    /// waiting on them; or, of those and the ones they issued, any in the last 15% of its life.
    /// </summary>
    private async Task<AlertFinding> ContractsAsync(AlertSubject subject, CancellationToken ct)
    {
        var now = AppClock.UtcNow;
        var (mine, active) = await data.LiveContractsAsync(now, ct).ConfigureAwait(false);
        return subject == AlertSubject.ContractsToYou
            ? Counted(subject, active.Where(ToYou).Select(c => (long)c.ContractId), nameof(OverviewText.AlertContractsToYouOther))
            : Counted(subject, active.Where(Expiring).Select(c => (long)c.ContractId), nameof(OverviewText.AlertContractsExpiringOther));

        bool ToYou(LiveContract c) => c.AssigneeId is { } to && mine.Contains(to);

        bool Expiring(LiveContract c)
        {
            if (c.DateExpired is not { } end) return false;
            if (!mine.Contains(c.ForCorporation ? c.IssuerCorporationId : c.IssuerId) && !ToYou(c)) return false;
            var life = end - c.DateIssued;
            return life > TimeSpan.Zero && now >= end - TimeSpan.FromTicks((long)(life.Ticks * 0.15));
        }
    }

    private static AlertFinding Counted(AlertSubject subject, IEnumerable<long> found, string family)
    {
        var ids = found.ToHashSet();
        return new(subject, ids, ids.Count == 0 ? "" : Plurals.Format(OverviewText.ResourceManager, family, ids.Count));
    }
}
