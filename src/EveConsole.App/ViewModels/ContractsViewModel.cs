using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── Shared formatting helpers ───────────────────────────────────────────────────

internal static class ContractFmt
{
    public static string Isk(decimal v)
    {
        var abs = Math.Abs(v);
        if (abs >= 1_000_000_000_000m) return $"{v / 1_000_000_000_000m:F2}T";
        if (abs >= 1_000_000_000m)     return $"{v / 1_000_000_000m:F2}B";
        if (abs >= 1_000_000m)         return $"{v / 1_000_000m:F2}M";
        if (abs >= 1_000m)             return $"{v / 1_000m:F1}K";
        return $"{v:N0}";
    }

    public static string TypeLabel(string type) => type switch
    {
        "item_exchange" => MarketText.ContractTypeItemExchange,
        "auction"       => MarketText.ContractTypeAuction,
        "courier"       => MarketText.ContractTypeCourier,
        "loan"          => MarketText.ContractTypeLoan,
        ""              => "",
        _               => string.Join(" ", type.Split('_')
                               .Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w)),
    };

    /// <summary>A status as a person reads it. ESI's own word, humanised, for one not listed.</summary>
    public static string StatusLabel(string status) => status switch
    {
        "outstanding"         => MarketText.ContractStatusOutstanding,
        "in_progress"         => MarketText.ContractStatusInProgress,
        "finished"            => MarketText.ContractStatusFinished,
        "finished_issuer"     => MarketText.ContractStatusFinishedIssuer,
        "finished_contractor" => MarketText.ContractStatusFinishedContractor,
        "cancelled"           => MarketText.ContractStatusCancelled,
        "rejected"            => MarketText.ContractStatusRejected,
        "failed"              => MarketText.ContractStatusFailed,
        "deleted"             => MarketText.ContractStatusDeleted,
        "reversed"            => MarketText.ContractStatusReversed,
        _ => string.Join(" ", status.Split('_')
                 .Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w)),
    };

    // A stored status only reflects the last time we saw the contract. Public listings and
    // owned contracts that age off ESI are retained as "outstanding" forever; if their expiry
    // has passed they're really gone, so present them as Expired.
    public static bool IsExpired(string status, DateTimeOffset? expired) =>
        status == "outstanding" && expired is { } e && e < DateTimeOffset.UtcNow;

    /// <summary>
    /// Still to be dealt with: outstanding and not yet expired, or accepted and in progress.
    ///
    /// <para>⚠️ In progress counts until its completion deadline — accepted plus the days it allows —
    /// and not after. Like an outstanding one, a contract that ages off ESI keeps the last status we
    /// saw, so a courier delivered or failed out of sight would otherwise stay "active" for good.
    /// One with no acceptance date stored counts, since nothing says it is over.</para>
    /// </summary>
    public static bool IsActive(ContractRecord c, DateTimeOffset now) => c.Status switch
    {
        "outstanding" => c.DateExpired is null || c.DateExpired > now,
        "in_progress" => c.DateAccepted is not { } accepted || c.DaysToComplete <= 0
                         || accepted.AddDays(c.DaysToComplete) > now,
        _             => false,
    };

    public static string EffectiveStatusLabel(string status, DateTimeOffset? expired) =>
        IsExpired(status, expired) ? MarketText.ContractExpired : StatusLabel(status);

    public static IBrush EffectiveStatusColor(string status, DateTimeOffset? expired) =>
        IsExpired(status, expired) ? Palette.Warn : StatusColor(status);

    public static IBrush StatusColor(string status) => status switch
    {
        "outstanding"  => Palette.Info,
        "in_progress"  => Palette.Accent,
        "finished"     => Palette.Good,
        "closed"       => Palette.TextDim,
        "cancelled"    => Palette.TextMuted,
        "rejected"     => Palette.Bad,
        "failed"       => Palette.Bad,
        "deleted"      => Palette.TextDim,
        "reversed"     => Palette.TextDim,
        _              => Palette.TextSecondary,
    };

    public static string Date(DateTimeOffset? d) =>
        d.HasValue ? d.Value.ToLocalTime().ToString(CommonText.DateMonthDayYearTime) : "—";

    /// <summary>An item's name as the screen shows it, in the interface language. ⚠️ Display only:
    /// the English map it is read from is what anything that matches goes on using.</summary>
    public static string ItemName(int typeId, IReadOnlyDictionary<int, string> typeNames) =>
        typeNames.TryGetValue(typeId, out var english)
            ? SdeNames.Type(typeId, english)
            : string.Format(CommonText.TypeNumbered, typeId);
}

// ── Row / detail view-models ────────────────────────────────────────────────────

/// <summary>
/// The unit prices the contract items are valued at: the asset-value market source on its
/// price type, and the app's build cost. Loaded once per contract load for every type on any
/// item, so building a detail pane stays a lookup.
/// </summary>
public sealed record ContractItemValues(IReadOnlyDictionary<int, double> MarketUnit, IReadOnlyDictionary<int, double> BuildUnit)
{
    public static readonly ContractItemValues None = new(new Dictionary<int, double>(), new Dictionary<int, double>());

    public static async Task<ContractItemValues> LoadAsync(AppDbContext db, IReadOnlyCollection<int> typeIds, CancellationToken ct = default)
    {
        if (typeIds.Count == 0) return None;
        var market = new Dictionary<int, double>();
        var settings = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings?.AssetValueConfigId is int configId)
        {
            var priceType = settings.AssetValuePriceType;
            market = await db.MarketItemPrices.AsNoTracking()
                .Where(p => p.ConfigId == configId && typeIds.Contains(p.TypeId))
                .ToDictionaryAsync(p => p.TypeId, p => priceType switch
                {
                    "Buy"  => p.BuyPrice,
                    "Sell" => p.SellPrice,
                    _      => p.Midpoint,
                }, ct);
        }
        var build = await db.BuildCosts.AsNoTracking()
            .Where(b => typeIds.Contains(b.TypeId) && b.TotalCost > 0)
            .ToDictionaryAsync(b => b.TypeId, b => (double)b.TotalCost, ct);
        return new ContractItemValues(market, build);
    }
}

public class ContractItemRowVm : ReactiveObject
{
    public string Kind      { get; }     // "Offered" / "Requested", as shown
    /// <summary>Offered by the issuer, rather than asked for. ⚠️ Rows are told apart by this,
    /// never by Kind: two translations of the words could be the same.</summary>
    public bool   IsOffered { get; }
    public IBrush KindColor { get; }
    public string TypeName  { get; }
    public string Quantity  { get; }
    public long   QuantityRaw { get; }
    public string Details   { get; }     // blueprint / singleton notes
    public int    TypeId    { get; }

    /// <summary>What the line is worth at market and to build: unit price times quantity, or
    /// "—" where the app has no price. The unit prices are in the tooltips.</summary>
    public double? MarketValueRaw { get; }
    public double? BuildValueRaw  { get; }
    public string  MarketValue    => MarketValueRaw is double m ? MarketFmt.Isk(m) : "—";
    public string  BuildValue     => BuildValueRaw  is double b ? MarketFmt.Isk(b) : "—";
    public string  MarketTip      { get; }
    public string  BuildTip       { get; }

    /// <summary>The last row of a list: the three columns summed, no item, no picture.</summary>
    public bool IsTotal { get; }

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
    public Task LoadIconAsync() => IsTotal ? Task.CompletedTask : ItemIcons.LoadAsync(TypeId, bmp => Icon = bmp, _isBlueprint);
    private readonly bool _isBlueprint;

    public bool HasItemLink => TypeId > 0 && !IsTotal;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);

    /// <summary>The totals row for a list of the rows above it.</summary>
    public ContractItemRowVm(IReadOnlyList<ContractItemRowVm> rows)
    {
        IsTotal   = true;
        Kind      = rows.Count > 0 ? rows[0].Kind : "";
        IsOffered = rows.Count > 0 && rows[0].IsOffered;
        KindColor = Palette.TextMuted;
        TypeName  = MarketText.ContractTotalRow;
        QuantityRaw = rows.Sum(r => r.QuantityRaw);
        Quantity  = QuantityRaw.ToString("N0");
        MarketValueRaw = rows.Any(r => r.MarketValueRaw is not null) ? rows.Sum(r => r.MarketValueRaw ?? 0) : null;
        BuildValueRaw  = rows.Any(r => r.BuildValueRaw  is not null) ? rows.Sum(r => r.BuildValueRaw  ?? 0) : null;
        var unpricedM = rows.Count(r => r.MarketValueRaw is null);
        var unpricedB = rows.Count(r => r.BuildValueRaw  is null);
        MarketTip = unpricedM > 0 ? string.Format(MarketText.TipLinesUnpriced, unpricedM) : MarketText.TipEveryLinePriced;
        BuildTip  = unpricedB > 0 ? string.Format(MarketText.TipLinesUncosted, unpricedB)   : MarketText.TipEveryLineCosted;
        Details   = "";
    }

    public ContractItemRowVm(ContractItem it, IReadOnlyDictionary<int, string> typeNames, ContractItemValues values)
    {
        IsOffered = it.IsIncluded;
        Kind      = it.IsIncluded ? MarketText.ItemOffered : MarketText.ItemRequested;
        KindColor = it.IsIncluded ? Palette.Good : Palette.Bad;
        TypeName  = ContractFmt.ItemName(it.TypeId, typeNames);
        TypeId    = it.TypeId;
        QuantityRaw = it.Quantity;
        Quantity  = it.Quantity.ToString("N0");
        _isBlueprint = it.IsBlueprintCopy == true || it.RawQuantity is < 0;

        MarketValueRaw = values.MarketUnit.TryGetValue(it.TypeId, out var mu) && mu > 0 ? mu * it.Quantity : null;
        BuildValueRaw  = values.BuildUnit.TryGetValue(it.TypeId,  out var bu) && bu > 0 ? bu * it.Quantity : null;
        MarketTip = MarketValueRaw is null ? MarketText.TipNoMarketPrice : string.Format(MarketText.TipIskPerUnitMarket, MarketFmt.Isk(mu));
        BuildTip  = BuildValueRaw  is null ? MarketText.TipNoBuildCost   : string.Format(MarketText.TipIskPerUnitBuild, MarketFmt.Isk(bu));

        var notes = new List<string>();
        if (it.IsBlueprintCopy == true || (it.RawQuantity is < -1))
            notes.Add(MarketText.ContractItemBpc);
        else if (it.RawQuantity == -1)
            notes.Add(MarketText.ContractItemBpo);
        if (it.Runs is > 0) notes.Add(string.Format(MarketText.ContractItemRuns, it.Runs));
        if (it.MaterialEfficiency is > 0 || it.TimeEfficiency is > 0)
            notes.Add($"ME {it.MaterialEfficiency ?? 0} / TE {it.TimeEfficiency ?? 0}");
        if (it.IsSingleton) notes.Add(MarketText.ContractItemAssembled);
        Details = string.Join(CommonText.ListSeparator, notes);
    }
}

public class ContractDetailVm : ReactiveObject
{
    public int    ContractId { get; }

    // ── Pulling the items on request ──────────────────────────────────────────
    //
    // A contract with no items stored may be one the sweep defers — a corporation's contract
    // another corporation issued — or one not swept yet. The button tries every endpoint the
    // contract has, once, and says what each answered; the owner reloads when something landed.
    private readonly Func<int, Task<string>>? _pull;
    public bool CanPull => _pull is not null && !HasItems && !IsPulling;

    /// <summary>⚠️ Not on a courier: ESI never lists a courier's cargo, so there is nothing to ask
    /// for — 142 of ours asked, 19 answered, not one line. Ours are entered by hand instead (<see cref="Cargo"/>).</summary>
    public bool ShowsPull => !HasItems && !IsCourier;

    /// <summary>The cargo entered by hand, on a courier we made; null on anything else.</summary>
    public CourierCargoVm? Cargo { get; }
    public bool HasCargo => Cargo is not null;

    private bool _isPulling;
    public bool IsPulling { get => _isPulling; private set { this.RaiseAndSetIfChanged(ref _isPulling, value); this.RaisePropertyChanged(nameof(CanPull)); } }

    private string _pullMessage = "";
    public string PullMessage { get => _pullMessage; private set => this.RaiseAndSetIfChanged(ref _pullMessage, value); }

    public async Task PullItemsAsync()
    {
        if (_pull is null || IsPulling) return;
        IsPulling   = true;
        PullMessage = MarketText.AskingEsi;
        try { PullMessage = await _pull(ContractId); }
        catch (Exception ex) { PullMessage = AppErrorLogger.Line("Pull failed", ex); }
        finally { IsPulling = false; }
    }
    public string Title      { get; }
    public string TypeLabel  { get; }
    public string Status     { get; }
    public IBrush StatusColor{ get; }
    public string Availability { get; }

    public string Issuer     { get; }
    public string Assignee   { get; }
    public string Acceptor   { get; }

    public string DateIssued    { get; }
    public string DateExpired   { get; }
    public string DateAccepted  { get; }
    public string DateCompleted { get; }

    public string StartLocation { get; }
    public string EndLocation   { get; }

    public string Price      { get; }
    public string Reward     { get; }
    public string Collateral { get; }
    public string Buyout     { get; }
    public string Volume     { get; }

    public bool   HasReward     { get; }
    public bool   HasCollateral { get; }
    public bool   HasBuyout     { get; }
    public bool   IsCourier     { get; }

    public ObservableCollection<ContractItemRowVm> Items { get; } = new();
    public bool HasItems => Items.Count > 0;

    /// <summary>The items in two lists, what the issuer offers and what they ask for, each ending
    /// in a totals row.</summary>
    public ObservableCollection<ContractItemRowVm> Offered   { get; } = new();
    public ObservableCollection<ContractItemRowVm> Requested { get; } = new();
    public bool HasOffered   => Offered.Count   > 0;
    public bool HasRequested => Requested.Count > 0;

    // ── Party links ───────────────────────────────────────────────────────────
    //
    // The issuer falls back to the issuing corporation exactly as the name does, so the link
    // always opens whoever the text names.
    private readonly long _issuerId;
    private readonly long _assigneeId;
    private readonly long _acceptorId;

    public bool HasIssuerLink   => _issuerId   > 0;
    public bool HasAssigneeLink => _assigneeId > 0;
    public bool HasAcceptorLink => _acceptorId > 0;

    public void OpenIssuer()   => Open(_issuerId);
    public void OpenAssignee() => Open(_assigneeId);
    public void OpenAcceptor() => Open(_acceptorId);

    // ── Pictures ──────────────────────────────────────────────────────────────
    //
    // Each party's portrait or logo, and each location's station or structure, beside its name.
    private Bitmap? _issuerIcon, _assigneeIcon, _acceptorIcon, _startIcon, _endIcon;
    public Bitmap? IssuerIcon   { get => _issuerIcon;   private set => this.RaiseAndSetIfChanged(ref _issuerIcon, value); }
    public Bitmap? AssigneeIcon { get => _assigneeIcon; private set => this.RaiseAndSetIfChanged(ref _assigneeIcon, value); }
    public Bitmap? AcceptorIcon { get => _acceptorIcon; private set => this.RaiseAndSetIfChanged(ref _acceptorIcon, value); }
    public Bitmap? StartIcon    { get => _startIcon;    private set => this.RaiseAndSetIfChanged(ref _startIcon, value); }
    public Bitmap? EndIcon      { get => _endIcon;      private set => this.RaiseAndSetIfChanged(ref _endIcon, value); }

    /// <summary>A party's picture: a character's portrait, a corporation's or alliance's logo.
    /// What it is comes from the resolver when it knows, the id's range when it does not.</summary>
    private static async Task LoadPartyIconAsync(long id, ContractNameResolver? resolver, Action<Bitmap> apply)
    {
        if (id <= 0) return;
        var kind = EntityLinks.KindOf(id, resolver?.CategoryOf(id));
        var url = kind switch
        {
            EntityKind.PlayerCorp or EntityKind.NpcCorp => $"https://images.evetech.net/corporations/{id}/logo?size=64",
            EntityKind.Alliance                         => $"https://images.evetech.net/alliances/{id}/logo?size=64",
            _                                           => $"https://images.evetech.net/characters/{id}/portrait?size=64",
        };
        if (await EveImageCache.GetAsync(url) is { } bmp) Avalonia.Threading.Dispatcher.UIThread.Post(() => apply(bmp));
    }

    /// <summary>A location's picture: its station or structure type's icon.</summary>
    private static async Task LoadLocationIconAsync(long? id, ContractNameResolver? resolver, Action<Bitmap> apply)
    {
        if (id is not > 0 || resolver is null) return;
        var typeId = await resolver.LocationTypeAsync(id.Value);
        if (typeId > 0) await ItemIcons.LoadAsync(typeId, apply);
    }

    private static void Open(long id)
    {
        if (id <= 0) return;
        EntityNavigator.Instance.Entity(EntityLinks.KindOf(id), id);
    }

    public ContractDetailVm(
        ContractRecord c,
        IReadOnlyList<ContractItem> items,
        IReadOnlyDictionary<int, string> typeNames,
        IReadOnlyDictionary<long, string> names,
        IReadOnlyDictionary<long, string> locations,
        ContractItemValues? values = null,
        Func<int, Task<string>>? pull = null,
        CourierCargoVm? cargo = null,
        ContractNameResolver? resolver = null)
    {
        values    ??= ContractItemValues.None;
        _pull       = pull;
        Cargo       = cargo;
        ContractId  = c.ContractId;
        // Why there are no items, when there are none: asked and refused, or not asked yet.
        if (items.Count == 0)
            _pullMessage = c.ItemsStatus == ContractsService.ItemsGoneUnread ? MarketText.ItemsClosedUnread
                         : c.ItemsStatus >= 400 ? string.Format(MarketText.ItemsHttpError, c.ItemsStatus)
                         : c.ItemsPulled        ? MarketText.ItemsNoneListed
                         :                        MarketText.ItemsNotAskedYet;
        Title       = string.IsNullOrWhiteSpace(c.Title) ? MarketText.NoTitle : c.Title!;
        TypeLabel   = ContractFmt.TypeLabel(c.Type);
        Status      = ContractFmt.EffectiveStatusLabel(c.Status, c.DateExpired);
        StatusColor = ContractFmt.EffectiveStatusColor(c.Status, c.DateExpired);
        Availability = c.Availability switch
        {
            "public"   => MarketText.AvailabilityPublic,
            "personal" => MarketText.AvailabilityPrivate,
            ""         => "",
            _          => ContractFmt.StatusLabel(c.Availability),
        };

        Issuer   = Party(names, c.IssuerId, c.IssuerCorporationId);
        Assignee = c.AssigneeId is > 0 ? Party(names, c.AssigneeId.Value, 0) : "—";
        Acceptor = c.AcceptorId is > 0 ? Party(names, c.AcceptorId.Value, 0) : "—";
        _issuerId   = c.IssuerId != 0 ? c.IssuerId : c.IssuerCorporationId;
        _assigneeId = c.AssigneeId ?? 0;
        _acceptorId = c.AcceptorId ?? 0;

        DateIssued    = ContractFmt.Date(c.DateIssued);
        DateExpired   = ContractFmt.Date(c.DateExpired);
        DateAccepted  = ContractFmt.Date(c.DateAccepted);
        DateCompleted = ContractFmt.Date(c.DateCompleted);

        StartLocation = Loc(locations, c.StartLocationId);
        EndLocation   = Loc(locations, c.EndLocationId);

        IsCourier     = c.Type == "courier";
        HasReward     = c.Reward > 0;
        HasCollateral = c.Collateral > 0;
        HasBuyout     = c.Buyout > 0;

        Price      = ContractFmt.Isk(c.Price)      + " ISK";
        Reward     = ContractFmt.Isk(c.Reward)     + " ISK";
        Collateral = ContractFmt.Isk(c.Collateral) + " ISK";
        Buyout     = ContractFmt.Isk(c.Buyout)     + " ISK";
        Volume     = $"{c.Volume:N1} m³";

        // By the name as shown, which is the interface language's.
        foreach (var it in items.OrderByDescending(i => i.IsIncluded)
                                 .ThenBy(i => typeNames.TryGetValue(i.TypeId, out var n) ? SdeNames.Type(i.TypeId, n) : "",
                                         StringComparer.CurrentCulture))
            Items.Add(new ContractItemRowVm(it, typeNames, values));

        var offered   = Items.Where(r => r.IsOffered).ToList();
        var requested = Items.Where(r => !r.IsOffered).ToList();
        foreach (var r in offered)   Offered.Add(r);
        if (offered.Count > 0)       Offered.Add(new ContractItemRowVm(offered));
        foreach (var r in requested) Requested.Add(r);
        if (requested.Count > 0)     Requested.Add(new ContractItemRowVm(requested));

        _ = Task.WhenAll(Items.Select(r => r.LoadIconAsync()));   // one batch, off the cache after the first time

        _ = LoadPartyIconAsync(_issuerId,   resolver, b => IssuerIcon   = b);
        _ = LoadPartyIconAsync(_assigneeId, resolver, b => AssigneeIcon = b);
        _ = LoadPartyIconAsync(_acceptorId, resolver, b => AcceptorIcon = b);
        _ = LoadLocationIconAsync(c.StartLocationId, resolver, b => StartIcon = b);
        if (IsCourier) _ = LoadLocationIconAsync(c.EndLocationId, resolver, b => EndIcon = b);
    }

    private static string Party(IReadOnlyDictionary<long, string> names, long id, int corpId)
    {
        if (id != 0 && names.TryGetValue(id, out var n) && !string.IsNullOrEmpty(n)) return n;
        if (id != 0) return $"ID {id}";
        if (corpId != 0 && names.TryGetValue(corpId, out var cn) && !string.IsNullOrEmpty(cn)) return cn;
        return "—";
    }

    /// <summary>A start or end location as shown: an NPC station in the interface language, a
    /// structure as its owner named it. The map it is read from stays English.</summary>
    private static string Loc(IReadOnlyDictionary<long, string> locations, long? id) =>
        id is > 0 && locations.TryGetValue(id.Value, out var n) && !string.IsNullOrEmpty(n)
            ? SdeNames.Location(id.Value, n) : (id is > 0 ? string.Format(MarketText.LocationNumbered, id) : "—");
}

public class ContractRowVm
{
    public ContractRecord Record { get; }

    public int    ContractId    { get; }
    public string TypeLabel     { get; }
    public string Status        { get; }
    public IBrush StatusColor   { get; }
    public string Issuer        { get; }
    public string Assignee      { get; }
    public string Acceptor      { get; }
    public string Region        { get; }
    public string Contents      { get; }
    public string DateIssued    { get; }
    public DateTimeOffset DateIssuedRaw { get; }
    public string DateExpires   { get; }
    /// <summary>Sorts a contract with no expiry last, after every one that has one.</summary>
    public DateTimeOffset DateExpiresRaw { get; }
    public string Price         { get; }
    public decimal PriceRaw     { get; }
    public string Reward        { get; }
    public decimal RewardRaw    { get; }
    public string Volume        { get; }

    // Filter helpers (not bound to the grid).
    public long? AssigneeId { get; }
    public long? AcceptorId { get; }
    public string SearchText { get; }
    public IReadOnlyCollection<string> Categories { get; }
    // Truly active right now = outstanding and not past expiry. "closed" rows (dropped off the
    // public list) and past-expiry rows are historical.
    public bool IsActive { get; }

    // ── Links ─────────────────────────────────────────────────────────────────
    //
    // Contents links only where the summary actually starts with an item name; a title, a bare
    // count or "(courier)" names nothing to open.
    public int  ContentsTypeId { get; }
    public bool HasContentsLink => ContentsTypeId > 0;
    public void OpenContents() => EntityNavigator.Instance.Item(ContentsTypeId);

    /// <summary>The issuing character where there is one, otherwise the issuing corporation —
    /// the same fallback the displayed name uses, so the link always matches the text.</summary>
    public bool HasIssuerLink => _issuerLinkId > 0;
    public void OpenIssuer() => EntityNavigator.Instance.Entity(
        EntityLinks.KindOf(_issuerLinkId), _issuerLinkId);

    /// <summary>Whose contract it is: the corporation when the character issued it on the
    /// corporation's behalf, else the character. What the From column shows — the character who
    /// clicked is in the tooltip, and in <see cref="Issuer"/>.</summary>
    public string From        { get; }
    public string FromTip     { get; }
    public bool   HasFromLink => _fromId > 0;
    public void   OpenFrom()  => EntityNavigator.Instance.Entity(EntityLinks.KindOf(_fromId), _fromId);
    private readonly long _fromId;

    public bool HasAssigneeLink => AssigneeId is > 0;
    public void OpenAssignee()
    {
        if (AssigneeId is not > 0) return;
        EntityNavigator.Instance.Entity(EntityLinks.KindOf(AssigneeId.Value), AssigneeId.Value);
    }

    private readonly long _issuerLinkId;

    public ContractRowVm(
        ContractRecord c,
        IReadOnlyList<ContractItem> items,
        IReadOnlyDictionary<int, string> typeNames,
        IReadOnlyDictionary<long, string> names,
        string region,
        IReadOnlyCollection<string> categories)
    {
        Record        = c;
        ContractId    = c.ContractId;
        IsActive      = ContractFmt.IsActive(c, DateTimeOffset.UtcNow);
        TypeLabel     = ContractFmt.TypeLabel(c.Type);
        Status        = ContractFmt.EffectiveStatusLabel(c.Status, c.DateExpired);
        StatusColor   = ContractFmt.EffectiveStatusColor(c.Status, c.DateExpired);
        Region        = region;
        Categories    = categories;

        Issuer   = c.IssuerId != 0 && names.TryGetValue(c.IssuerId, out var iN) && iN.Length > 0
            ? iN
            : (names.TryGetValue(c.IssuerCorporationId, out var icN) && icN.Length > 0 ? icN : $"ID {c.IssuerId}");
        // Matches the name above: the character when one is named, otherwise the corporation.
        _issuerLinkId = c.IssuerId != 0 ? c.IssuerId : c.IssuerCorporationId;

        _fromId = c.ForCorporation && c.IssuerCorporationId != 0 ? c.IssuerCorporationId : c.IssuerId;
        From    = names.TryGetValue(_fromId, out var fromName) && fromName.Length > 0 ? fromName : $"ID {_fromId}";
        FromTip = c.ForCorporation && c.IssuerId != 0
            ? string.Format(MarketText.TipIssuedForCorp, Issuer)
            : MarketText.TipOpenEntity;
        AssigneeId = c.AssigneeId;
        AcceptorId = c.AcceptorId;
        Assignee = c.AssigneeId is > 0
            ? (names.TryGetValue(c.AssigneeId.Value, out var aN) && aN.Length > 0 ? aN : $"ID {c.AssigneeId}")
            : "—";
        Acceptor = c.AcceptorId is > 0
            ? (names.TryGetValue(c.AcceptorId.Value, out var cN) && cN.Length > 0 ? cN : $"ID {c.AcceptorId}")
            : "—";

        DateIssuedRaw = c.DateIssued;
        DateIssued    = c.DateIssued.ToLocalTime().ToString(CommonText.DateMonthDayTime);
        DateExpiresRaw = c.DateExpired ?? DateTimeOffset.MaxValue;
        DateExpires    = c.DateExpired is { } exp ? exp.ToLocalTime().ToString(CommonText.DateMonthDayTime) : "—";
        PriceRaw      = c.Price;
        Price         = c.Price  > 0 ? ContractFmt.Isk(c.Price)  : "—";
        RewardRaw     = c.Reward;
        Reward        = c.Reward > 0 ? ContractFmt.Isk(c.Reward) : "—";
        Volume        = c.Volume > 0 ? $"{c.Volume:N0}" : "—";

        // Contents summary: title if present, else a compact item summary.
        var included = items.Where(i => i.IsIncluded).ToList();
        if (!string.IsNullOrWhiteSpace(c.Title))
            Contents = c.Title!;
        else if (included.Count == 1)
        {
            Contents       = $"{ContractFmt.ItemName(included[0].TypeId, typeNames)} ×{included[0].Quantity:N0}";
            ContentsTypeId = included[0].TypeId;
        }
        else if (included.Count > 1)
        {
            // The summary leads with the first item's name, so that is what the link opens.
            Contents       = string.Format(MarketText.ContractContentsAndMore,
                                 ContractFmt.ItemName(included[0].TypeId, typeNames), included.Count - 1);
            ContentsTypeId = included[0].TypeId;
        }
        else if (items.Count > 0)
            Contents = string.Format(MarketText.ContractContentsItems, items.Count);
        else
            Contents = c.Type == "courier" ? MarketText.ContractContentsCourier : "—";

        SearchText = string.Join(" ",
            new[] { c.Title ?? "" }.Concat(items.Select(Name))).ToLowerInvariant();

        string Name(ContractItem i) => typeNames.TryGetValue(i.TypeId, out var n) ? n : string.Format(CommonText.TypeNumbered, i.TypeId);
    }
}

public class ContractPartyOption
{
    public string Label { get; }
    public long?  Id    { get; }
    public ContractPartyOption(string label, long? id) { Label = label; Id = id; }
    public override string ToString() => Label;
}

/// <summary>
/// What the Scope filter narrows to: everything stored, or the contracts a party is on either
/// end of — from it, to it, or accepted by it. "From" is the issuing character, or the
/// corporation when the character issued it on the corporation's behalf: a contract made out
/// for a corporation is the corporation's, not the member's who clicked. "To" is the assignee;
/// and a contract accepted for a corporation lands on the corporation as acceptor, which is
/// where it shows.
///
/// <para>⚠️ Not the polling owner. The filter used to be "Owner", meaning which token's view of
/// the contract this was — every party that can see a contract stores its own copy — which is not
/// a question anyone at the screen is asking.</para>
/// </summary>
public class ContractScopeOption
{
    public string Label { get; }
    /// <summary>The parties in scope, or null for everything stored.</summary>
    public IReadOnlySet<long>? Ids { get; }
    public ContractScopeOption(string label, IReadOnlySet<long>? ids) { Label = label; Ids = ids; }
    public override string ToString() => Label;

    /// <summary>Whether the contract is from, to, or accepted by a party in scope.</summary>
    public bool Covers(ContractRowVm r)
    {
        if (Ids is null) return true;
        var c    = r.Record;
        var from = c.ForCorporation ? c.IssuerCorporationId : c.IssuerId;
        return Ids.Contains(from)
            || (r.AssigneeId is { } a && Ids.Contains(a))
            || (r.AcceptorId is { } x && Ids.Contains(x));
    }
}

// ── Name / location resolver (shared by both tabs) ──────────────────────────────

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The gate is a SemaphoreSlim used only with WaitAsync, which never makes a wait handle; there is nothing to free.")]
public class ContractNameResolver
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly EsiClient                       _esi;
    private readonly AppErrorLogger                  _errorLogger;
    /// <summary>
    /// Concurrent because one resolver instance serves the Contracts tab and the Overview's
    /// notification detail, and the latter formats four notifications at once. As a plain
    /// Dictionary, simultaneous writes corrupted it — and a torn dictionary does not merely throw
    /// once, it goes on losing entries and returning wrong names for the life of the view model.
    /// </summary>
    private readonly ConcurrentDictionary<long, string> _names = new();

    /// <summary>What each resolved id is, as the name cache or ESI said — "character",
    /// "corporation", "alliance", "faction". Kept apart from the persisted copy because that write
    /// can fail, and the answer is still right for this session.</summary>
    private readonly ConcurrentDictionary<long, string> _categories = new();

    /// <summary>
    /// What an id resolved as, or null when nothing said. Asked after <see cref="ResolveAsync"/>.
    ///
    /// <para>⚠️ Better than any id-range guess: older alliances and corporations were numbered
    /// from the character range, so only the category tells a logo from a portrait.</para>
    /// </summary>
    public string? CategoryOf(long id) =>
        _categories.TryGetValue(id, out var c) && c.Length > 0 && c != "_unresolved" ? c : null;

    /// <summary>
    /// Only one resolve runs at a time.
    ///
    /// <para>The concurrent dictionary makes each individual write safe; it does not make the
    /// method's check-fetch-store cycle atomic. Two callers still both find an id missing, both
    /// wait on the database and ESI, and both fetch it — which matters here because the
    /// bad-id binary split deliberately spends 400s against ESI's shared error limit, and paying
    /// that twice for the same ids is exactly what the limit exists to discourage. Holding the
    /// gate across the whole cycle means the second caller finds the answer already cached.</para>
    /// </summary>
    private readonly SemaphoreSlim _resolveGate = new(1, 1);

    public ContractNameResolver(IDbContextFactory<AppDbContext> dbFactory, EsiClient esi, AppErrorLogger errorLogger)
    {
        _dbFactory   = dbFactory;
        _esi         = esi;
        _errorLogger = errorLogger;
    }

    // Resolves character / corp / alliance IDs to names. Order: in-memory cache → persistent
    // UniverseNames table → local Characters/Corporations → ESI. Names are immutable, so anything
    // fetched from ESI is written to UniverseNames and never fetched again (this session or future).
    public async Task<IReadOnlyDictionary<long, string>> ResolveAsync(IEnumerable<long> ids)
    {
        await _resolveGate.WaitAsync();
        try
        {
        var need = ids.Where(id => id > 0 && !_names.ContainsKey(id)).Distinct().ToList();
        if (need.Count > 0)
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            // 1. Persistent name cache — populated across sessions.
            foreach (var u in await db.UniverseNames.AsNoTracking()
                         .Where(u => need.Contains(u.EntityId))
                         .Select(u => new { u.EntityId, u.Name, u.Category })
                         .ToListAsync())
            {
                _names[u.EntityId] = u.Name;
                if (u.Category.Length > 0) _categories[u.EntityId] = u.Category;
            }

            // 2. Local (authoritative) tables for anything the cache missed.
            var miss = need.Where(id => !_names.ContainsKey(id)).ToList();
            if (miss.Count > 0)
            {
                foreach (var kv in await db.Characters.Where(c => miss.Contains(c.Id))
                             .ToDictionaryAsync(c => c.Id, c => c.Name))
                {
                    _names[kv.Key]      = kv.Value;
                    _categories[kv.Key] = "character";
                }

                var intMiss = miss.Where(id => id <= int.MaxValue).Select(id => (int)id).ToList();
                foreach (var kv in await db.Corporations.Where(c => intMiss.Contains(c.Id))
                             .ToDictionaryAsync(c => (long)c.Id, c => c.Name))
                {
                    _names[kv.Key]      = kv.Value;
                    _categories[kv.Key] = "corporation";
                }
            }

            // 3. ESI for the remainder (int64-capable). universe/names returns 404 for the WHOLE
            // batch if any single id is invalid (a deleted entity), so a naive batch of 1000 blanks
            // everyone when one id is bad. universe/names rejects such a batch with 400 (or 404 on
            // older gateways). Resolve with binary-split fallback: on 400/404, split and recurse to
            // isolate the bad id(s); a genuinely-invalid id (isolated to size 1) is cached with an
            // empty name so it isn't re-fetched. Transient failures (420/5xx/network) skip the chunk
            // without blacklisting, to be retried on a later load.
            var fetch = need.Where(id => !_names.ContainsKey(id)).Distinct().ToList();
            var resolved = new List<UniverseName>();

            async Task ResolveChunkAsync(List<long> chunk)
            {
                if (chunk.Count == 0) return;
                if (chunk.Count > 1000)
                {
                    for (int i = 0; i < chunk.Count; i += 1000)
                        await ResolveChunkAsync(chunk.Skip(i).Take(1000).ToList());
                    return;
                }

                // Splitting bad-id batches generates 400s that count against ESI's shared error
                // limit — back off rather than push over it (bounded: the limit resets ~60s).
                for (int waited = 0; _esi.IsErrorLimitBlocked && waited < 40; waited++)
                    try { await Task.Delay(2000); } catch { return; }

                try
                {
                    foreach (var n in await _esi.GetNamesAsync(chunk))
                    {
                        _names[n.Id] = n.Name;
                        if (n.Category is { Length: > 0 }) _categories[n.Id] = n.Category;
                        resolved.Add(new UniverseName { EntityId = n.Id, Name = n.Name, Category = n.Category });
                    }
                }
                catch (System.Net.Http.HttpRequestException ex)
                    when (ex.StatusCode is System.Net.HttpStatusCode.NotFound
                                        or System.Net.HttpStatusCode.BadRequest)
                {
                    if (chunk.Count == 1)
                    {
                        // Definitively invalid id (deleted character etc.) — cache empty so we
                        // stop retrying it this session and in future ones.
                        _names[chunk[0]] = "";
                        resolved.Add(new UniverseName { EntityId = chunk[0], Name = "", Category = "_unresolved" });
                        return;
                    }
                    int mid = chunk.Count / 2;
                    await ResolveChunkAsync(chunk.Take(mid).ToList());
                    await ResolveChunkAsync(chunk.Skip(mid).ToList());
                }
                catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "GetNames", ex); }
            }

            await ResolveChunkAsync(fetch);

            // Persist newly-resolved names so future sessions skip the ESI round-trip.
            if (resolved.Count > 0)   // NOSONAR - the local function ResolveChunkAsync above fills "resolved"; the analyser does not follow it.
            {
                try
                {
                    var have = (await db.UniverseNames.AsNoTracking()
                            .Where(u => resolved.Select(r => r.EntityId).Contains(u.EntityId))
                            .Select(u => u.EntityId).ToListAsync())
                        .ToHashSet();
                    var fresh = resolved.Where(r => !have.Contains(r.EntityId))
                        .GroupBy(r => r.EntityId).Select(g => g.First()).ToList();
                    if (fresh.Count > 0)
                    {
                        db.UniverseNames.AddRange(fresh);
                        await db.SaveChangesAsync();
                    }
                }
                catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "PersistNames", ex); }
            }
        }

        var map = new Dictionary<long, string>();
        foreach (var id in ids.Where(id => id > 0).Distinct())
            map[id] = _names.TryGetValue(id, out var n) ? n : "";
        return map;
        }
        finally { _resolveGate.Release(); }
    }

    // Resolves moon IDs to names via /universe/moons/{id}/ (universe/names can't) — cached in
    // UniverseNames (category "moon"), one ESI call per new moon.
    public async Task<IReadOnlyDictionary<int, string>> ResolveMoonsAsync(IEnumerable<int> moonIds)
    {
        var ids = moonIds.Where(m => m > 0).Distinct().ToList();
        var result = new Dictionary<int, string>();
        if (ids.Count == 0) return result;

        var longIds = ids.Select(i => (long)i).ToList();
        await using var db = await _dbFactory.CreateDbContextAsync();
        foreach (var kv in await db.UniverseNames.AsNoTracking()
                     .Where(u => longIds.Contains(u.EntityId))
                     .ToDictionaryAsync(u => (int)u.EntityId, u => u.Name))
            result[kv.Key] = kv.Value;

        var fresh = new List<UniverseName>();
        foreach (var m in ids.Where(i => !result.ContainsKey(i)))
        {
            try
            {
                var moon = await _esi.GetMoonAsync(m);
                if (moon is { Name.Length: > 0 })
                {
                    result[m] = moon.Name;
                    fresh.Add(new UniverseName { EntityId = m, Name = moon.Name, Category = "moon" });
                }
            }
            catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "GetMoon", ex); }
        }

        if (fresh.Count > 0)
        {
            try
            {
                // INSERT OR IGNORE rather than read-then-add. The old form asked which ids were
                // already stored and inserted the rest, which is only safe if nothing else writes
                // in between — and something does: two resolvers running together both saw a moon
                // missing and both tried to add it, failing on the primary key a millisecond
                // apart. Letting the database settle it removes the window entirely.
                //
                // Every NOT NULL column is named. PulledAt is the only nullable one, and it is
                // given a value rather than skipped so the row records when it was fetched.
                foreach (var f in fresh.GroupBy(x => x.EntityId).Select(g => g.First()))
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                         INSERT INTO "UniverseNames" ("EntityId", "Name", "Category", "PulledAt")
                         VALUES ({f.EntityId}, {f.Name}, {f.Category}, {DateTimeOffset.UtcNow:o}) ON CONFLICT DO NOTHING
                         """);
            }
            catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "PersistMoons", ex); }
        }
        return result;
    }

    // Resolves station / structure location IDs to names.
    public async Task<IReadOnlyDictionary<long, string>> ResolveLocationsAsync(IEnumerable<long> ids)
    {
        var result = new Dictionary<long, string>();
        var idList = ids.Where(id => id > 0).Distinct().ToList();
        if (idList.Count == 0) return result;

        await using var db = await _dbFactory.CreateDbContextAsync();

        var stationIds = idList.Where(id => id < 100_000_000L).Select(id => (int)id).ToList();
        if (stationIds.Count > 0)
            foreach (var kv in await db.SdeStations.Where(s => stationIds.Contains(s.StationId))
                         .ToDictionaryAsync(s => (long)s.StationId, s => s.Name))
                result[kv.Key] = kv.Value;

        var structIds = idList.Where(id => id >= 100_000_000L).ToList();
        if (structIds.Count > 0)
            foreach (var kv in await db.EsiStructureNames.Where(s => structIds.Contains(s.StructureId))
                         .ToDictionaryAsync(s => s.StructureId, s => s.Name))
                result[kv.Key] = kv.Value;

        return result;
    }

    /// <summary>
    /// What a station or structure is, for its picture: an NPC station's type from the SDE, a
    /// structure's as ESI named it (an Astrahus, a Keepstar). 0 when neither knows it.
    /// </summary>
    public async Task<int> LocationTypeAsync(long id)
    {
        if (id <= 0) return 0;
        await using var db = await _dbFactory.CreateDbContextAsync();
        if (id < 100_000_000L)
        {
            var station = (int)id;
            return await db.SdeStations.AsNoTracking().Where(s => s.StationId == station)
                       .Select(s => s.StationTypeId).FirstOrDefaultAsync() ?? 0;
        }
        return await db.EsiStructureNames.AsNoTracking().Where(s => s.StructureId == id)
                   .Select(s => s.TypeId).FirstOrDefaultAsync();
    }
}

// ── Parent view-model (hosts the two tabs) ──────────────────────────────────────

public class ContractsViewModel : ReactiveObject, IDisposable
{
    public void Dispose()
    {
        Owned.Life.Dispose();
        GC.SuppressFinalize(this);
    }

    public OwnedContractsViewModel  Owned  { get; }
    public PublicContractsViewModel Public { get; }

    /// <summary>Which tab is showing. Bound two-way, so selecting a contract from elsewhere can
    /// bring the owned list forward rather than landing on whichever tab was last open.</summary>
    private int _tabIndex;
    public int TabIndex
    {
        get => _tabIndex;
        set => this.RaiseAndSetIfChanged(ref _tabIndex, value);
    }

    /// <summary>
    /// Shows a specific contract: the owned tab, with that row selected so the detail pane fills
    /// in. Used by the Order Tracker-s contract link.
    /// </summary>
    public void SelectById(int contractId)
    {
        TabIndex = 0;
        Owned.SelectById(contractId);
    }

    /// <summary>Shows a public contract on its own: the public tab, listing only it. Used by the
    /// Item Browser's Contracts tab.</summary>
    public void SelectPublicById(int contractId)
    {
        TabIndex = 1;
        Public.SelectById(contractId);
    }

    public ContractsViewModel(
        IDbContextFactory<AppDbContext> dbFactory, EsiClient esi, AppErrorLogger errorLogger, ContractsService? contracts = null)
    {
        var names = new ContractNameResolver(dbFactory, esi, errorLogger);
        Owned  = new OwnedContractsViewModel(dbFactory, errorLogger, names, contracts);
        Public = new PublicContractsViewModel(dbFactory, errorLogger, names, contracts);
    }

    /// <summary>What an alert opens: the corporation and personal tab, on every character and
    /// personal corporation, active contracts only, soonest to expire first.</summary>
    public void ShowActivePersonal()
    {
        TabIndex = 0;
        Owned.ShowActivePersonal();
    }
}

// ── Tab 1: corporation & personal contracts ─────────────────────────────────────

public class OwnedContractsViewModel : ReactiveObject
{
    /// <summary>Ended with the tool (<see cref="ContractsViewModel.Dispose"/>).</summary>
    internal ToolLife Life { get; } = new();

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AppErrorLogger                  _errorLogger;
    private readonly ContractNameResolver            _names;
    private bool _initialized;

    private List<ContractRowVm> _all = [];
    private IReadOnlyDictionary<int, List<ContractItem>> _itemsByContract = new Dictionary<int, List<ContractItem>>();
    private IReadOnlyDictionary<int, string> _typeNames = new Dictionary<int, string>();
    private ContractItemValues _values = ContractItemValues.None;
    private IReadOnlyDictionary<long, string> _partyNames = new Dictionary<long, string>();
    private IReadOnlyDictionary<long, string> _locations = new Dictionary<long, string>();

    // Reassigned wholesale on each filter/load — a single notification instead of one per row,
    // which is what makes tens of thousands of public contracts bind without stalling the UI.
    private IReadOnlyList<ContractRowVm> _rows = [];
    public IReadOnlyList<ContractRowVm> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    public ObservableCollection<ContractScopeOption> Scopes     { get; } = new();
    public ObservableCollection<ContractPartyOption> Assignees  { get; } = new();
    public ObservableCollection<ContractPartyOption> Acceptors  { get; } = new();
    /// <summary>"Active" and "All statuses", then the statuses the stored contracts are in.</summary>
    public ObservableCollection<Choice<string>>      Statuses   { get; } = new();

    private ContractScopeOption? _selectedScope;
    public ContractScopeOption? SelectedScope
    {
        get => _selectedScope;
        set { this.RaiseAndSetIfChanged(ref _selectedScope, value); ApplyFilter(); }
    }

    private Choice<string>? _selectedStatus;
    public Choice<string>? SelectedStatus
    {
        get => _selectedStatus;
        set { this.RaiseAndSetIfChanged(ref _selectedStatus, value); ApplyFilter(); }
    }

    // Values no status label is: a translation that gives "Active" and a status the same words
    // cannot make them one entry.
    private static readonly Choice<string> AllStatuses  = new("*all", MarketText.FilterAllStatuses);
    /// <summary>Outstanding and not past its expiry — the default, as on the public tab.</summary>
    private static readonly Choice<string> ActiveStatus = new("*active", MarketText.FilterActive);

    private int _pendingSelect;
    private int _reloadedFor;

    /// <summary>
    /// Selects a contract by id, from wherever it was clicked. ⚠️ The row has to be on screen
    /// to be selected, and three things could keep it off: the filters, which are widened to
    /// everything when they hide it; a load still running, which is waited for; and a contract
    /// stored since the last load, which gets one reload. A click that did all of that and
    /// still found nothing says so, rather than opening the tool on whatever was selected before.
    /// </summary>
    public void SelectById(int contractId)
    {
        if (contractId <= 0) return;
        if (!_initialized || IsLoading) { _pendingSelect = contractId; return; }

        if (_all.All(r => r.ContractId != contractId))
        {
            if (_reloadedFor != contractId)
            {
                _reloadedFor   = contractId;
                _pendingSelect = contractId;
                _ = LoadAsync();
            }
            else StatusText = string.Format(MarketText.ContractNotStored, contractId);
            return;
        }

        if (Rows.All(r => r.ContractId != contractId))
        {
            _selectedScope    = Scopes.FirstOrDefault();    this.RaisePropertyChanged(nameof(SelectedScope));
            _selectedAssignee = Assignees.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedAssignee));
            _selectedAcceptor = Acceptors.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedAcceptor));
            _selectedStatus   = AllStatuses;                this.RaisePropertyChanged(nameof(SelectedStatus));
            ApplyFilter();
        }
        SelectedRow = Rows.FirstOrDefault(r => r.ContractId == contractId);
    }

    private ContractPartyOption? _selectedAssignee;
    public ContractPartyOption? SelectedAssignee
    {
        get => _selectedAssignee;
        set { this.RaiseAndSetIfChanged(ref _selectedAssignee, value); ApplyFilter(); }
    }

    private ContractPartyOption? _selectedAcceptor;
    public ContractPartyOption? SelectedAcceptor
    {
        get => _selectedAcceptor;
        set { this.RaiseAndSetIfChanged(ref _selectedAcceptor, value); ApplyFilter(); }
    }

    private ContractRowVm? _selectedRow;
    public ContractRowVm? SelectedRow
    {
        get => _selectedRow;
        set { this.RaiseAndSetIfChanged(ref _selectedRow, value); BuildDetail(); }
    }

    private ContractDetailVm? _detail;
    public ContractDetailVm? Detail
    {
        get => _detail;
        private set => this.RaiseAndSetIfChanged(ref _detail, value);
    }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    /// <summary>Set by the view: sorts the grid by a column, ascending.</summary>
    public Action<string>? SortBy { get; set; }

    /// <summary>The scope on every character and personal corporation, active contracts only,
    /// soonest to expire first — what an alert about outstanding contracts opens on.</summary>
    public void ShowActivePersonal()
    {
        if (!_initialized) { _showActivePersonalPending = true; return; }
        _selectedScope    = Scopes.Count > 1 ? Scopes[1] : Scopes.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedScope));
        _selectedAssignee = Assignees.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedAssignee));
        _selectedAcceptor = Acceptors.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedAcceptor));
        _selectedStatus   = ActiveStatus;               this.RaisePropertyChanged(nameof(SelectedStatus));
        ApplyFilter();
        SortBy?.Invoke(nameof(ContractRowVm.DateExpiresRaw));
    }
    private bool _showActivePersonalPending;

    private readonly ContractsService? _contracts;

    /// <summary>The detail pane's pull: one call per endpoint, and a reload when items landed,
    /// so the row's contents and the pane both show them.</summary>
    private async Task<string> PullItemsAsync(int contractId)
    {
        if (_contracts is null) return MarketText.NotAvailable;
        var r = await _contracts.PullItemsNowAsync(contractId);
        if (r.Stored) { _reloadedFor = 0; _pendingSelect = contractId; await LoadAsync(); }
        return r.Message;
    }

    public OwnedContractsViewModel(
        IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger, ContractNameResolver names,
        ContractsService? contracts = null)
    {
        _contracts   = contracts;
        _dbFactory   = dbFactory;
        _errorLogger = errorLogger;
        _names       = names;
        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        Polls = new PolledReload(ReadChangesAsync);
        Life.OnOwnersChanged(() => _ = RefreshOwnerScopesAsync());
        _ = LoadAsync();
    }

    /// <summary>
    /// The scope list's characters and corporations, for one added or removed
    /// (<see cref="OwnerList"/>).
    /// </summary>
    /// <remarks>
    /// ⚠️ Not the full load: that also resets every filter — scope, assignee, acceptor, status —
    /// which is right for the Refresh button and wrong for something that happens on its own.
    /// Synced in place, so the scope picked stays picked; the alliance entries are left as the
    /// last load found them. "All characters and corporations" is rebuilt, since its set of
    /// owners is what changed, and the filter re-applied if it was the one in use.
    /// </remarks>
    private async Task RefreshOwnerScopesAsync()
    {
        if (!_initialized || IsLoading || Scopes.Count < 2) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var chars = await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync();
            var corps = await db.Corporations.AsNoTracking().Select(c => new { c.Id, c.Name, c.Ticker, c.IsPersonal }).ToListAsync();

            var mine = chars.Select(c => c.Id)
                .Concat(corps.Where(c => c.IsPersonal).Select(c => (long)c.Id))
                .ToHashSet();
            var allMine = new ContractScopeOption(MarketText.ScopeAllCharsCorps, mine);

            var wanted = new List<ContractScopeOption> { Scopes[0], allMine };
            wanted.AddRange(chars.OrderBy(c => c.Name).Select(c => new ContractScopeOption(c.Name, new HashSet<long> { c.Id })));
            wanted.AddRange(corps.OrderBy(c => c.Name).Select(c => new ContractScopeOption($"{c.Name} [{c.Ticker}]", new HashSet<long> { c.Id })));
            wanted.AddRange(Scopes.Where(o => o.Ids is { Count: 1 } ids && o.Label != MarketText.ScopeAllCharsCorps
                                              && EntityLinks.KindOf(ids.First()) == EntityKind.Alliance));

            static string Key(ContractScopeOption o) =>
                o.Ids is null ? "*"
                : o.Label == MarketText.ScopeAllCharsCorps ? "mine"
                : string.Join(",", o.Ids.Order());

            var before = _selectedScope;
            ListSync.Sync(Scopes, wanted, Key);

            // The kept "mine" entry still carries the old set: replace it with the new one.
            var at = Scopes.ToList().FindIndex(o => Key(o) == "mine");
            if (at >= 0 && !Scopes[at].Ids!.SetEquals(mine)) Scopes[at] = allMine;

            var selected = before is null ? null
                         : Key(before) == "mine" ? Scopes[at]
                         : Scopes.FirstOrDefault(o => Key(o) == Key(before));
            if (!ReferenceEquals(selected, before) || selected is null)
            {
                _selectedScope = selected ?? (Scopes.Count > 1 ? Scopes[1] : Scopes.FirstOrDefault());
                this.RaisePropertyChanged(nameof(SelectedScope));
                ApplyFilter();
            }
        }
        catch (Exception ex) { _errorLogger.Log(nameof(OwnedContractsViewModel), nameof(RefreshOwnerScopesAsync), ex); }
    }

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusText = MarketText.LoadingContracts;
        try
        {
            await _changesRead;   // it puts its rows in place as it ends, over newer ones otherwise
            await ReadAsync(keepView: false);
            StatusText = _all.Count == 0 ? MarketText.NoContractsStored : "";

            // A click that arrived while this was loading.
            if (_pendingSelect > 0) { var id = _pendingSelect; _pendingSelect = 0; IsLoading = false; SelectById(id); }
            if (_showActivePersonalPending) { _showActivePersonalPending = false; ShowActivePersonal(); }
        }
        catch (Exception ex)
        {
            _errorLogger.Log("OwnedContractsViewModel", "LoadAsync", ex);
            StatusText = AppErrorLogger.Line("Error loading contracts", ex);
        }
        finally { IsLoading = false; }
    }

    /// <summary>Contracts polled while the app runs.</summary>
    public PolledReload Polls { get; }

    private Task _changesRead = Task.CompletedTask;

    /// <summary>
    /// Shows what the polls have changed since the list was read, with the filters and the contract
    /// picked left as they are. Nothing changed: nothing is touched.
    /// </summary>
    internal async Task ReadChangesAsync()
    {
        if (IsLoading || !_changesRead.IsCompleted) { Polls.Polled(open: true); return; }
        await (_changesRead = ReadLoggedAsync());

        async Task ReadLoggedAsync()
        {
            try
            {
                await ReadAsync(keepView: _initialized);
                if (_all.Count > 0) StatusText = "";
            }
            catch (Exception ex) { _errorLogger.Log(nameof(OwnedContractsViewModel), nameof(ReadChangesAsync), ex); }
        }
    }

    /// <summary>What of a contract can change after it is made, and is shown.</summary>
    private readonly record struct Seen(
        long OwnerId, int ContractId, string Status, bool Active, long? AcceptorId,
        DateTimeOffset? Accepted, DateTimeOffset? Completed, decimal Price, int Items);

    private static Seen SeenOf(ContractRecord c, int items) => new(
        c.OwnerId, c.ContractId, c.Status, ContractFmt.IsActive(c, DateTimeOffset.UtcNow), c.AcceptorId,
        c.DateAccepted, c.DateCompleted, c.Price, items);

    private HashSet<Seen> _seen = [];

    private async Task ReadAsync(bool keepView)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();

        var contracts = await db.EsiContracts.AsNoTracking()
            .Where(c => c.OwnerType == "character" || c.OwnerType == "corporation")
            .ToListAsync();

        var cids = contracts.Select(c => c.ContractId).Distinct().ToList();
        var items = await db.EsiContractItems.AsNoTracking()
            .Where(i => cids.Contains(i.ContractId))
            .ToListAsync();
        var itemsByContract = items.GroupBy(i => i.ContractId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var seen = contracts.Select(c => SeenOf(c, itemsByContract.GetValueOrDefault(c.ContractId)?.Count ?? 0)).ToHashSet();
        if (keepView && seen.SetEquals(_seen)) return;

        var typeIds = items.Select(i => i.TypeId).Distinct().ToList();
        var typeNames = await db.SdeTypes.Where(t => typeIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name);
        var values = await ContractItemValues.LoadAsync(db, typeIds);

        // The parties the scope filter offers: every character and corporation the app
        // knows, and which corporations are the user's own.
        var chars = await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync();
        var corps = await db.Corporations.AsNoTracking().Select(c => new { c.Id, c.Name, c.Ticker, c.IsPersonal }).ToListAsync();

        // Resolve party names (issuer / assignee / acceptor / issuer corp).
        var partyIds = contracts.SelectMany(c => new[]
        {
            c.IssuerId, c.AssigneeId ?? 0, c.AcceptorId ?? 0, (long)c.IssuerCorporationId,
        });
        var partyNames = await _names.ResolveAsync(partyIds);

        var locations = await _names.ResolveLocationsAsync(
            contracts.SelectMany(c => new[] { c.StartLocationId ?? 0, c.EndLocationId ?? 0 }));

        // Item names in the interface language before the rows are built (ContractFmt.ItemName).
        await SdeNames.EnsureLoadedAsync();

        // Everything read, and put in place in one go: a click on a row while it was being read
        // still found the rows and their items as they were.
        (_itemsByContract, _typeNames, _values, _partyNames, _locations) = (itemsByContract, typeNames, values, partyNames, locations);
        var before = _seen;
        _seen = seen;

        _all = contracts
            .Select(c => new ContractRowVm(
                c,
                _itemsByContract.TryGetValue(c.ContractId, out var its) ? its : [],
                _typeNames, _partyNames, "", []))
            .ToList();

        // Build combos. The scope opens on the user's own side of the table: every
        // character, and the corporations marked personal.
        var mine = chars.Select(c => c.Id)
            .Concat(corps.Where(c => c.IsPersonal).Select(c => (long)c.Id))
            .ToHashSet();
        var scopes = new List<ContractScopeOption>
        {
            new(MarketText.ScopeAllOwners, null),
            new(MarketText.ScopeAllCharsCorps, mine),
        };
        foreach (var c in chars.OrderBy(c => c.Name))
            scopes.Add(new ContractScopeOption(c.Name, new HashSet<long> { c.Id }));
        foreach (var c in corps.OrderBy(c => c.Name))
            scopes.Add(new ContractScopeOption($"{c.Name} [{c.Ticker}]", new HashSet<long> { c.Id }));

        // Then every alliance a stored contract is made out to: most outstanding contracts
        // are put up to an alliance, for anyone in it to accept, rather than to a person.
        var alliances = _all
            .SelectMany(r => new[] { r.AssigneeId ?? 0, r.AcceptorId ?? 0 })
            .Where(id => id > 0 && EntityLinks.KindOf(id) == EntityKind.Alliance)
            .Distinct()
            .Select(id => (Id: id, Name: _partyNames.TryGetValue(id, out var n) && n.Length > 0 ? n : string.Format(MarketText.AllianceNumbered, id)))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var a in alliances)
            scopes.Add(new ContractScopeOption(a.Name, new HashSet<long> { a.Id }));

        var assignees = PartyOptions(_all.Select(r => r.AssigneeId), MarketText.AllAssignees);
        var acceptors = PartyOptions(_all.Select(r => r.AcceptorId), MarketText.AllAcceptors);

        var statuses = new List<Choice<string>> { ActiveStatus, AllStatuses };
        foreach (var s in _all.Select(r => r.Status).Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            statuses.Add(new(s, s));

        if (keepView)
        {
            KeepView(scopes, assignees, acceptors, statuses, before);
            return;
        }

        Replace(Scopes, scopes);
        Replace(Assignees, assignees);
        Replace(Acceptors, acceptors);
        Replace(Statuses, statuses);

        _selectedScope    = Scopes.Count > 1 ? Scopes[1] : Scopes.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedScope));
        _selectedAssignee = Assignees.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedAssignee));
        _selectedAcceptor = Acceptors.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedAcceptor));
        _selectedStatus   = ActiveStatus;               this.RaisePropertyChanged(nameof(SelectedStatus));

        _initialized = true;
        ApplyFilter();
    }

    private static void Replace<T>(ObservableCollection<T> target, List<T> with)
    {
        target.Clear();
        foreach (var item in with) target.Add(item);
    }

    /// <summary>The rows just read, under the filters and with the contract picked as they were.</summary>
    private void KeepView(List<ContractScopeOption> scopes, List<ContractPartyOption> assignees,
        List<ContractPartyOption> acceptors, List<Choice<string>> statuses, HashSet<Seen> before)
    {
        var (scope, assignee, acceptor, status) = (_selectedScope, _selectedAssignee, _selectedAcceptor, _selectedStatus);
        var picked = _selectedRow;
        var detail = _detail;

        static string ScopeKey(ContractScopeOption o) => o.Label + "|" + (o.Ids is null ? "*" : string.Join(",", o.Ids.Order()));

        // ⚠️ Synced, not rebuilt, and the filters put back after: a box whose picked entry goes
        // from its list clears the filter, which would list every contract for a moment.
        _syncing = true;
        try
        {
            ListSync.Sync(Scopes, scopes, ScopeKey);
            ListSync.Sync(Assignees, assignees, o => o.Id ?? 0);
            ListSync.Sync(Acceptors, acceptors, o => o.Id ?? 0);
            ListSync.Sync(Statuses, statuses, o => o.Value);
            SelectedScope    = Scopes.FirstOrDefault(o => scope is not null && ScopeKey(o) == ScopeKey(scope))
                            ?? Scopes.FirstOrDefault(o => o.Label == scope?.Label) ?? Scopes[1];
            SelectedAssignee = Assignees.FirstOrDefault(o => o.Id == assignee?.Id) ?? Assignees[0];
            SelectedAcceptor = Acceptors.FirstOrDefault(o => o.Id == acceptor?.Id) ?? Acceptors[0];
            SelectedStatus   = Statuses.FirstOrDefault(o => o.Value == status?.Value) ?? ActiveStatus;
        }
        finally { _syncing = false; }

        Rows = FilteredRows();
        var row = picked is null ? null : Rows.FirstOrDefault(r => r.ContractId == picked.ContractId);

        // ⚠️ The detail as it is where its contract hasn't changed: a courier's cargo may be half typed in it.
        if (row is not null && detail is not null
            && _seen.Where(s => s.ContractId == row.ContractId).ToHashSet().SetEquals(before.Where(s => s.ContractId == row.ContractId)))
        {
            _selectedRow = row;
            this.RaisePropertyChanged(nameof(SelectedRow));
            Detail = detail;
        }
        else SelectedRow = row ?? (Rows.Count > 0 ? Rows[0] : null);
    }

    private bool _syncing;

    private List<ContractPartyOption> PartyOptions(IEnumerable<long?> ids, string allLabel)
    {
        var target = new List<ContractPartyOption> { new(allLabel, null) };
        foreach (var id in ids.Where(i => i is > 0).Select(i => i!.Value).Distinct()
                     .OrderBy(i => _partyNames.TryGetValue(i, out var n) && n.Length > 0 ? n : $"ID {i}"))
        {
            var label = _partyNames.TryGetValue(id, out var n) && n.Length > 0 ? n : $"ID {id}";
            target.Add(new ContractPartyOption(label, id));
        }
        return target;
    }

    private void ApplyFilter()
    {
        if (!_initialized || _syncing) return;

        var rows = FilteredRows();

        Rows = rows;

        if (SelectedRow is null || !rows.Contains(SelectedRow))
            SelectedRow = rows.FirstOrDefault();
    }

    private List<ContractRowVm> FilteredRows()
    {
        // One row per contract: every party that can see one stores its own copy.
        IEnumerable<ContractRowVm> q = _all.GroupBy(r => r.ContractId).Select(g => g.First());

        // The scope: contracts from, to, or accepted by a party in it.
        if (SelectedScope is { Ids: not null } scope)
            q = q.Where(scope.Covers);

        if (SelectedAssignee?.Id is { } aid) q = q.Where(r => r.AssigneeId == aid);
        if (SelectedAcceptor?.Id is { } cid) q = q.Where(r => r.AcceptorId == cid);
        if (SelectedStatus == ActiveStatus) q = q.Where(r => r.IsActive);
        else if (SelectedStatus is { } status && status != AllStatuses) q = q.Where(r => r.Status == status.Value);

        return q.OrderByDescending(r => r.DateIssuedRaw).ToList();
    }

    private void BuildDetail()
    {
        if (SelectedRow is null) { Detail = null; return; }
        var c = SelectedRow.Record;
        var items = _itemsByContract.TryGetValue(c.ContractId, out var its) ? its : new List<ContractItem>();

        // A courier made by the character or corporation this row is for: its cargo, entered by
        // hand — not one we were handed to carry.
        var cargo = c.Type == "courier" && (c.IssuerId == c.OwnerId || c.IssuerCorporationId == c.OwnerId)
            ? new CourierCargoVm(_dbFactory, c) : null;
        Detail = new ContractDetailVm(c, items, _typeNames, _partyNames, _locations, _values, PullItemsAsync, cargo, _names);
    }
}

// ── Tab 2: public contracts ─────────────────────────────────────────────────────

// Server-side paged view: filtering, sorting and paging all run against the whole table in the DB,
// so only one page (PageSize rows) is materialised, and issuer names are resolved for just that page.
public class PublicContractsViewModel : ReactiveObject
{
    private const int PageSize = 200;

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AppErrorLogger                  _errorLogger;
    private readonly ContractNameResolver            _names;
    private bool _initialized;

    private IReadOnlyDictionary<int, List<ContractItem>> _itemsByContract = new Dictionary<int, List<ContractItem>>();
    private IReadOnlyDictionary<int, string> _typeNames = new Dictionary<int, string>();
    private ContractItemValues _values = ContractItemValues.None;
    private IReadOnlyDictionary<long, string> _partyNames = new Dictionary<long, string>();
    private IReadOnlyDictionary<long, string> _locations = new Dictionary<long, string>();

    // Market-group tree, for root-category resolution and category-filter descendant sets.
    private Dictionary<int, int?>   _parentOf   = new();
    private Dictionary<int, string> _mgName     = new();
    private Dictionary<int, List<int>> _childrenOf = new();

    private IReadOnlyList<ContractRowVm> _rows = [];
    public IReadOnlyList<ContractRowVm> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    public ObservableCollection<ContractRegionOption> Regions    { get; } = new();

    /// <summary>The top-level market groups, by id: the name shown is the interface language's,
    /// so the filter goes by the id and never by the words.</summary>
    public ObservableCollection<Choice<int>>          Categories { get; } = new();
    public IReadOnlyList<Choice<string>>               StatusOptions { get; } =
    [
        new("Active",     MarketText.FilterActive),
        new("Historical", MarketText.FilterHistorical),
        new("All",        MarketText.FilterAllContracts),
    ];

    // Matches the Contents column: the title if any, else the first item's type name (included
    // items first, then by record). The subquery is a PK-indexed seek per row, so it's cheap.
    private const string ContentsSortExpr =
        "COALESCE(NULLIF(TRIM(c.\"Title\"), ''), " +
        "(SELECT t.\"Name\" FROM \"EsiContractItems\" i JOIN \"SdeTypes\" t ON t.\"TypeId\" = i.\"TypeId\" " +
        "WHERE i.\"ContractId\" = c.\"ContractId\" ORDER BY i.\"IsIncluded\" DESC, i.\"RecordId\" LIMIT 1), '')";

    // Sort is server-side (whole table), driven by this combo — the grid's own column sort would
    // only reorder the current page, which is the confusing behaviour we're replacing.
    public IReadOnlyList<ContractSortOption> SortOptions { get; } =
    [
        new(MarketText.SortPriceLowHigh,  "CAST(c.\"Price\" AS DOUBLE PRECISION) ASC, c.\"ContractId\" DESC"),
        new(MarketText.SortPriceHighLow,  "CAST(c.\"Price\" AS DOUBLE PRECISION) DESC, c.\"ContractId\" DESC"),
        new(MarketText.SortNewest,       "c.\"DateIssued\" DESC"),
        new(MarketText.SortOldest,       "c.\"DateIssued\" ASC"),
        new(MarketText.SortRewardHighLow, "CAST(c.\"Reward\" AS DOUBLE PRECISION) DESC, c.\"ContractId\" DESC"),
        new(MarketText.SortVolumeHighLow, "CAST(c.\"Volume\" AS DOUBLE PRECISION) DESC, c.\"ContractId\" DESC"),
        new(MarketText.SortContentsAz,   ContentsSortExpr + " ASC, c.\"ContractId\" DESC"),
    ];

    private ContractSortOption _selectedSort;
    public ContractSortOption SelectedSort
    {
        get => _selectedSort;
        set { this.RaiseAndSetIfChanged(ref _selectedSort, value ?? SortOptions[0]); ResetToFirstPageAndReload(); }
    }

    private string _selectedStatus = "Active";
    public Choice<string> SelectedStatus
    {
        get => StatusOptions.FirstOrDefault(o => o.Value == _selectedStatus) ?? StatusOptions[0];
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            _selectedStatus = value.Value;
            this.RaisePropertyChanged();
            ResetToFirstPageAndReload();
        }
    }

    // The value is ESI's type, or empty for every type.
    public IReadOnlyList<Choice<string>> ContractTypeOptions { get; } =
    [
        new("",              MarketText.ContractTypeAll),
        new("item_exchange", MarketText.ContractTypeItemExchange),
        new("auction",       MarketText.ContractTypeAuction),
        new("courier",       MarketText.ContractTypeCourier),
    ];

    private string _selectedContractType = "";
    public Choice<string> SelectedContractType
    {
        get => ContractTypeOptions.FirstOrDefault(o => o.Value == _selectedContractType) ?? ContractTypeOptions[0];
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            _selectedContractType = value.Value;
            this.RaisePropertyChanged();
            ResetToFirstPageAndReload();
        }
    }

    private ContractRegionOption? _selectedRegion;
    public ContractRegionOption? SelectedRegion
    {
        get => _selectedRegion;
        set { this.RaiseAndSetIfChanged(ref _selectedRegion, value); ResetToFirstPageAndReload(); }
    }

    /// <summary>Every category: no market group, so the filter adds nothing.</summary>
    private static readonly Choice<int> AllCategories = new(0, MarketText.AllCategories);

    private Choice<int> _selectedCategory = AllCategories;
    public Choice<int> SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedCategory, value);
            ResetToFirstPageAndReload();
        }
    }

    private string _typeFilter = "";
    public string TypeFilter
    {
        get => _typeFilter;
        set { this.RaiseAndSetIfChanged(ref _typeFilter, value); _ = DebounceReloadAsync(); }
    }

    private ContractRowVm? _selectedRow;
    public ContractRowVm? SelectedRow
    {
        get => _selectedRow;
        set { this.RaiseAndSetIfChanged(ref _selectedRow, value); BuildDetail(); }
    }

    private ContractDetailVm? _detail;
    public ContractDetailVm? Detail
    {
        get => _detail;
        private set => this.RaiseAndSetIfChanged(ref _detail, value);
    }

    // ── Paging ──────────────────────────────────────────────────────────────────
    private int _currentPage = 1;
    public int CurrentPage
    {
        get => _currentPage;
        private set { this.RaiseAndSetIfChanged(ref _currentPage, value); RaisePaging(); }
    }

    private int _totalCount;
    public int TotalCount
    {
        get => _totalCount;
        private set { this.RaiseAndSetIfChanged(ref _totalCount, value); RaisePaging(); }
    }

    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
    public bool CanPrev => CurrentPage > 1;
    public bool CanNext => CurrentPage < TotalPages;
    public string PageInfo => TotalCount == 0
        ? MarketText.NoResults
        : string.Format(MarketText.PageOfContracts, CurrentPage, TotalPages, TotalCount);

    private void RaisePaging()
    {
        this.RaisePropertyChanged(nameof(TotalPages));
        this.RaisePropertyChanged(nameof(CanPrev));
        this.RaisePropertyChanged(nameof(CanNext));
        this.RaisePropertyChanged(nameof(PageInfo));
    }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public ReactiveCommand<Unit, Unit> RefreshCommand      { get; }
    public ReactiveCommand<Unit, Unit> ClearFiltersCommand { get; }
    public ReactiveCommand<Unit, Unit> FirstPageCommand    { get; }
    public ReactiveCommand<Unit, Unit> PrevPageCommand     { get; }
    public ReactiveCommand<Unit, Unit> NextPageCommand     { get; }
    public ReactiveCommand<Unit, Unit> LastPageCommand     { get; }

    private readonly ContractsService? _contracts;

    /// <summary>The detail pane's pull, and a reload of the page when items landed.</summary>
    private async Task<string> PullItemsAsync(int contractId)
    {
        if (_contracts is null) return MarketText.NotAvailable;
        var r = await _contracts.PullItemsNowAsync(contractId);
        if (r.Stored) await ReloadPageAsync();
        return r.Message;
    }

    public PublicContractsViewModel(
        IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger, ContractNameResolver names,
        ContractsService? contracts = null)
    {
        _contracts   = contracts;
        _dbFactory   = dbFactory;
        _errorLogger = errorLogger;
        _names       = names;
        _selectedSort = SortOptions[0];

        RefreshCommand      = ReactiveCommand.CreateFromTask(ReloadPageAsync);
        ClearFiltersCommand = ReactiveCommand.Create(() =>
        {
            _typeFilter = ""; this.RaisePropertyChanged(nameof(TypeFilter));
            _selectedCategory = AllCategories; this.RaisePropertyChanged(nameof(SelectedCategory));
            ResetToFirstPageAndReload();
        });
        FirstPageCommand = ReactiveCommand.Create(() => GoToPage(1));
        PrevPageCommand  = ReactiveCommand.Create(() => GoToPage(CurrentPage - 1));
        NextPageCommand  = ReactiveCommand.Create(() => GoToPage(CurrentPage + 1));
        LastPageCommand  = ReactiveCommand.Create(() => GoToPage(TotalPages));

        _ = InitAsync();
    }

    private void GoToPage(int page)
    {
        int target = Math.Clamp(page, 1, TotalPages);
        if (target == CurrentPage || !_initialized) return;
        CurrentPage = target;
        _ = ReloadPageAsync();
    }

    private void ResetToFirstPageAndReload()
    {
        _onlyContract = null;   // any filter the user touches means the whole list again
        if (!_initialized) return;
        _currentPage = 1; this.RaisePropertyChanged(nameof(CurrentPage)); RaisePaging();
        _ = ReloadPageAsync();
    }

    // ── One contract, from elsewhere ────────────────────────────────────────────
    //
    // A link from another tool lists the one contract, every filter open so none can hide it.
    // Touching any filter goes back to the list (ResetToFirstPageAndReload).

    private int? _onlyContract;
    private bool _reloadWhenDone;

    public void SelectById(int contractId)
    {
        if (contractId <= 0) return;
        _onlyContract = contractId;
        _typeFilter = "";                       this.RaisePropertyChanged(nameof(TypeFilter));
        _selectedCategory = AllCategories;      this.RaisePropertyChanged(nameof(SelectedCategory));
        _selectedStatus = "All";                this.RaisePropertyChanged(nameof(SelectedStatus));
        _selectedContractType = "";             this.RaisePropertyChanged(nameof(SelectedContractType));
        _selectedRegion = Regions.FirstOrDefault(); this.RaisePropertyChanged(nameof(SelectedRegion));
        _currentPage = 1; this.RaisePropertyChanged(nameof(CurrentPage)); RaisePaging();

        // Before the first load the tool's own start will list it; during one, the next load does.
        if (!_initialized) return;
        if (IsLoading) { _reloadWhenDone = true; return; }
        _ = ReloadPageAsync();
    }

    // Coalesce rapid typing into a single reload.
    private int _filterGen;
    private async Task DebounceReloadAsync()
    {
        if (!_initialized) return;
        int gen = ++_filterGen;
        try { await Task.Delay(350); } catch { return; }
        if (gen == _filterGen) ResetToFirstPageAndReload();
    }

    private async Task InitAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var mgs = await db.SdeMarketGroups.AsNoTracking().ToListAsync();
            _parentOf = mgs.ToDictionary(g => g.MarketGroupId, g => g.ParentGroupId);
            _mgName   = mgs.ToDictionary(g => g.MarketGroupId, g => g.Name);
            _childrenOf = mgs.Where(g => g.ParentGroupId is not null)
                .GroupBy(g => g.ParentGroupId!.Value)
                .ToDictionary(gr => gr.Key, gr => gr.Select(g => g.MarketGroupId).ToList());

            // The categories and regions are named in the interface language, and listed in the
            // order of the names shown; the filters go by their ids.
            await SdeNames.EnsureLoadedAsync();

            Categories.Clear();
            Categories.Add(AllCategories);
            foreach (var category in mgs.Where(g => g.ParentGroupId == null)
                         .Select(g => new Choice<int>(g.MarketGroupId, SdeNames.MarketGroup(g.MarketGroupId, g.Name)))
                         .OrderBy(c => c.Label, StringComparer.CurrentCulture))
                Categories.Add(category);

            var regionIds = await db.EsiContracts.Where(c => c.OwnerType == "public")
                .Select(c => c.RegionId).Distinct().ToListAsync();
            var regionNames = await db.SdeRegions.Where(r => regionIds.Contains(r.RegionId))
                .ToDictionaryAsync(r => r.RegionId, r => r.Name);

            Regions.Clear();
            Regions.Add(new ContractRegionOption(MarketText.AllRegions, null));
            foreach (var option in regionNames
                         .Select(kv => new ContractRegionOption(SdeNames.Region(kv.Key, kv.Value), kv.Key))
                         .OrderBy(o => o.Label, StringComparer.CurrentCulture))
                Regions.Add(option);

            _selectedRegion = Regions.FirstOrDefault();
            this.RaisePropertyChanged(nameof(SelectedRegion));
            _initialized = true;
            await ReloadPageAsync();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("PublicContractsViewModel", "InitAsync", ex);
            StatusText = AppErrorLogger.Line("Error initialising public contracts", ex);
        }
    }

    // Builds the WHERE clause + positional parameters ({0},{1}…) from the current filters. Item-based
    // filters (type name, category) use EXISTS against the item table; the category set is a bounded
    // list of the selected root's descendant market-group ids, inlined as safe integer literals.
    private (string Where, object[] Parameters) BuildFilter()
    {
        var parts = new List<string> { "c.\"OwnerType\" = 'public'" };
        var ps    = new List<object>();

        if (_onlyContract is { } only)
        {
            parts.Add($"c.\"ContractId\" = {{{ps.Count}}}");
            ps.Add(only);
        }

        if (_selectedRegion?.RegionId is int rid)
        {
            parts.Add($"c.\"RegionId\" = {{{ps.Count}}}");
            ps.Add(rid);
        }

        var contractType = _selectedContractType.Length > 0 ? _selectedContractType : null;
        if (contractType is not null)
        {
            parts.Add($"c.\"Type\" = {{{ps.Count}}}");
            ps.Add(contractType);
        }

        // A real date, not a string formatted the way SQLite happens to store one. Postgres has a
        // real timestamptz column and refuses "timestamp with time zone > text"; SQLite binds a
        // DateTimeOffset to exactly this format anyway, so both get what they expect.
        var now = DateTimeOffset.UtcNow;
        if (_selectedStatus == "Active")
        {
            parts.Add($"c.\"Status\" = 'outstanding' AND (c.\"DateExpired\" IS NULL OR c.\"DateExpired\" > {{{ps.Count}}})");
            ps.Add(now);
        }
        else if (_selectedStatus == "Historical")
        {
            parts.Add($"NOT (c.\"Status\" = 'outstanding' AND (c.\"DateExpired\" IS NULL OR c.\"DateExpired\" > {{{ps.Count}}}))");
            ps.Add(now);
        }

        var typeF = _typeFilter.Trim();
        if (typeF.Length > 0)
        {
            // The English name, or the name the screen shows: the types whose name in the
            // interface language holds the text are added by id, as integer literals.
            var shownIds = SdeNames.Find(SdeNameKind.Type, typeF);
            var orShown  = shownIds.Count == 0 ? ""
                : $" OR i.\"TypeId\" IN ({string.Join(",", shownIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)))})";
            parts.Add($"EXISTS (SELECT 1 FROM \"EsiContractItems\" i JOIN \"SdeTypes\" t ON t.\"TypeId\" = i.\"TypeId\" "
                    + $"WHERE i.\"ContractId\" = c.\"ContractId\" AND (t.\"Name\" LIKE {{{ps.Count}}}{orShown}))");
            ps.Add($"%{typeF}%");
        }

        if (_selectedCategory.Value > 0)
        {
            var ids = DescendantGroupIds(_selectedCategory.Value);
            if (ids.Count > 0)
                parts.Add($"EXISTS (SELECT 1 FROM \"EsiContractItems\" i JOIN \"SdeTypes\" t ON t.\"TypeId\" = i.\"TypeId\" "
                        + $"WHERE i.\"ContractId\" = c.\"ContractId\" AND t.\"MarketGroupId\" IN ({string.Join(",", ids)}))");
        }

        return (string.Join(" AND ", parts), ps.ToArray());
    }

    private List<int> DescendantGroupIds(int rootId)
    {
        var result = new List<int>();
        var stack  = new Stack<int>();
        stack.Push(rootId);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            result.Add(id);
            if (_childrenOf.TryGetValue(id, out var kids))
                foreach (var k in kids) stack.Push(k);
        }
        return result;
    }

    private async Task ReloadPageAsync()
    {
        if (!_initialized || IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var (where, ps) = BuildFilter();

            // Filter values (type name, region) are passed as parameters via `ps`; only the
            // placeholder string, the fixed sort expression and computed integers are interpolated,
            // so this is not an injection vector despite EF1002.
#pragma warning disable EF1002, EF1003
            // Count of the WHOLE filtered set (no ORDER BY/LIMIT so EF can wrap it in COUNT).
            int total = await db.EsiContracts   // NOSONAR - the WHERE is BuildFilter's fixed SQL: chosen values are parameters, ids are integers.
                .FromSqlRaw($"SELECT * FROM \"EsiContracts\" AS c WHERE {where}", ps)
                .AsNoTracking().CountAsync();
            TotalCount = total;

            int pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
            if (_currentPage > pages) { _currentPage = pages; this.RaisePropertyChanged(nameof(CurrentPage)); RaisePaging(); }
            int offset = (_currentPage - 1) * PageSize;

            // One page, sorted DB-side.
            var contracts = total == 0
                ? new List<ContractRecord>()
                : await db.EsiContracts.FromSqlRaw(   // NOSONAR - BuildFilter's WHERE (values as parameters), a sort from SortOptions, paging as ints.
                        $"SELECT * FROM \"EsiContracts\" AS c WHERE {where} " +
                        $"ORDER BY {_selectedSort.Sql} LIMIT {PageSize} OFFSET {offset}", ps)
                    .AsNoTracking().ToListAsync();
#pragma warning restore EF1002, EF1003

            var cids = contracts.Select(c => c.ContractId).Distinct().ToList();
            var items = cids.Count == 0 ? new List<ContractItem>()
                : await db.EsiContractItems.AsNoTracking().Where(i => cids.Contains(i.ContractId)).ToListAsync();
            _itemsByContract = items.GroupBy(i => i.ContractId).ToDictionary(g => g.Key, g => g.ToList());

            var typeIds = items.Select(i => i.TypeId).Distinct().ToList();
            var types = await db.SdeTypes.Where(t => typeIds.Contains(t.TypeId))
                .Select(t => new { t.TypeId, t.Name, t.MarketGroupId }).ToListAsync();
            _typeNames = types.ToDictionary(t => t.TypeId, t => t.Name);
            _values    = await ContractItemValues.LoadAsync(db, typeIds);
            var typeCategory = types.ToDictionary(t => t.TypeId, t => RootCategory(t.MarketGroupId));

            var regionIds = contracts.Select(c => c.RegionId).Distinct().ToList();
            var regionNames = await db.SdeRegions.Where(r => regionIds.Contains(r.RegionId))
                .ToDictionaryAsync(r => r.RegionId, r => r.Name);

            // Names only for this page's issuers — cheap, and cached across pages/sessions.
            _partyNames = await _names.ResolveAsync(
                contracts.SelectMany(c => new[] { c.IssuerId, (long)c.IssuerCorporationId }));
            _locations  = await _names.ResolveLocationsAsync(
                contracts.SelectMany(c => new[] { c.StartLocationId ?? 0, c.EndLocationId ?? 0 }));

            var rows = contracts.Select(c =>
            {
                var its = _itemsByContract.TryGetValue(c.ContractId, out var list) ? list : new List<ContractItem>();
                var cats = its.Select(i => typeCategory.TryGetValue(i.TypeId, out var cc) ? cc : "")
                              .Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var region = regionNames.TryGetValue(c.RegionId, out var rn) ? SdeNames.Region(c.RegionId, rn) : "";
                return new ContractRowVm(c, its, _typeNames, _partyNames, region, cats);
            }).ToList();

            Rows = rows;
            SelectedRow = rows.FirstOrDefault();
            StatusText = _onlyContract is { } only ? string.Format(MarketText.ShowingOneContract, only) : "";
        }
        catch (Exception ex)
        {
            _errorLogger.Log("PublicContractsViewModel", "ReloadPageAsync", ex);
            StatusText = AppErrorLogger.Line("Error loading public contracts", ex);
        }
        finally
        {
            IsLoading = false;
            if (_reloadWhenDone) { _reloadWhenDone = false; _ = ReloadPageAsync(); }
        }
    }

    // Walks the market-group tree to the top-level ancestor's name (for a row's category tags).
    private string RootCategory(int? marketGroupId)
    {
        if (marketGroupId is not { } id) return "";
        int guard = 0;
        while (_parentOf.TryGetValue(id, out var parent) && parent is { } p && guard++ < 32)
            id = p;
        return _mgName.TryGetValue(id, out var name) ? name : "";
    }

    private void BuildDetail()
    {
        if (SelectedRow is null) { Detail = null; return; }
        var c = SelectedRow.Record;
        var items = _itemsByContract.TryGetValue(c.ContractId, out var its) ? its : new List<ContractItem>();
        Detail = new ContractDetailVm(c, items, _typeNames, _partyNames, _locations, _values, PullItemsAsync, resolver: _names);
    }
}

public class ContractRegionOption
{
    public string Label    { get; }
    public int?   RegionId { get; }
    public ContractRegionOption(string label, int? regionId) { Label = label; RegionId = regionId; }
    public override string ToString() => Label;
}

public class ContractSortOption
{
    public string Label { get; }
    public string Sql   { get; }   // ORDER BY expression (trusted, not user input)
    public ContractSortOption(string label, string sql) { Label = label; Sql = sql; }
    public override string ToString() => Label;
}
