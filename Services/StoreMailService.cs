using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.WebStore;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// The shop's correspondence: reads mail sent to a store's character, does what it says, and
/// replies.
///
/// <para><b>Why this exists.</b> A sale posting only tells buyers what the prices were when the
/// seller last posted it. Everything after that — is it still in stock, what does it cost now,
/// can I order two — was a question asked in chat and answered by hand, several times a day. The
/// answers are all already in this database. This lets a buyer ask for them directly.</para>
///
/// <para><b>⚠️ Nothing is answered until the shop is switched on, and never retrospectively.</b>
/// A character's inbox holds months of unrelated mail, and a shop that replied to all of it on
/// first run would send hundreds of messages that cannot be recalled. Only mail that arrived
/// after <see cref="Store.ListenFrom"/> is considered, and that mark is moved forward every time
/// a store is enabled — so switching a shop off for a week and back on does not make it answer
/// the week it missed.</para>
///
/// <para><b>Every mail is recorded, answered or not.</b> Rejections and things it could not
/// parse create no order and would otherwise vanish, taking with them the only evidence of why a
/// buyer got no reply.</para>
/// </summary>
public partial class StoreMailService(
    IDbContextFactory<AppDbContext> dbFactory,
    EveMailService                  mail,
    EsiClient                       esi,
    SalePostingService              postings,
    OrderFulfilmentService          fulfilment,
    MailBudget                      budget,
    OrderLabelService               labels,
    AppErrorLogger                  errorLogger,
    StoreNeedService                needs)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// ⚠️ A ceiling on replies per pass, per store. Not a performance guard — a runaway guard.
    /// Every reply is a real mail to a real person, and a parser bug or a duplicated inbox could
    /// otherwise send hundreds before anyone noticed. What is skipped is not lost: it stays
    /// unprocessed and is picked up next pass, a minute later.
    /// </summary>
    private const int MaxRepliesPerPass = 10;

    /// <summary>
    /// How many times a failed read-only command is tried again before it is left alone.
    ///
    /// <para>⚠️ Bounded, because the failure may be permanent — a body ESI will always refuse is
    /// not going to be accepted on the fifth attempt, and retrying it every minute forever would
    /// fill the log with the same rejection. Three attempts covers a transient outage and stops
    /// well short of that.</para>
    /// </summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// What answering one mail costs against the rate limit: fetch its body, send the reply, mark
    /// it read. All three are char-social, the same 600-per-15-minutes as everything else the
    /// character's mail does.
    /// </summary>
    private const int CallsPerMail = 3;

    /// <summary>How long after sending someone the usage before it would be sent again.</summary>
    private static readonly TimeSpan HelpSilence = TimeSpan.FromHours(24);

    private Task? _loop;
    private CancellationTokenSource? _cts;

    // ── What the background-process view shows ────────────────────────────────
    public DateTimeOffset? LastRunAt  { get; private set; }
    public DateTimeOffset? NextRunAt  { get; private set; }
    public string          StatusText { get; private set; } = DataText.NotRunYet;

    public void Start(CancellationToken outerCt = default)
    {
        if (_loop is not null) return;

        // ⚠️ Linked to a source of our own. Every caller leaves the parameter at its default,
        // so until now nothing could stop this loop once started — and the lease has to be
        // able to, the moment this client stops being the worker.
        _cts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        var ct = _cts.Token;

        _loop = Task.Run(async () =>
        {
            // Background for the ESI gate: never holds the slot kept for whatever the user is
            // doing. Inside the lambda, so a RunOnceAsync the user forces stays interactive.
            using var _ = EsiClient.Background();

            while (!ct.IsCancellationRequested)
            {
                try { await RunOnceAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    StatusText = string.Format(SalesText.MailStorePassFailed, ex.Message);
                    errorLogger.Log(nameof(StoreMailService), "poll", ex);
                }

                LastRunAt = DateTimeOffset.UtcNow;
                NextRunAt = LastRunAt + Interval;

                try { await Task.Delay(Interval, ct); }
                catch (OperationCanceledException) { return; }
            }
        }, ct);
    }

    /// <summary>
    /// Stops the store-mail poll, and leaves it startable again.
    ///
    /// <para>⚠️ Both fields cleared. _loop is what Start guards on, and a
    /// CancellationTokenSource stays cancelled once it has been — keeping either would make
    /// the next Start a silent no-op for the rest of the session.</para>
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        if (_loop is not null)
            try { await _loop; } catch (OperationCanceledException) { }

        _cts.Dispose();
        _cts  = null;
        _loop = null;
    }

    /// <summary>One pass over every open shop. Public so the Stores tool can force one.</summary>
    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // ⚠️ !IsDeleted as well as Enabled. A deleted store is closed on the way out, but relying
        // on that alone would mean one row edited by hand — or a future path that forgets — could
        // leave a shop nobody can see quietly answering mail.
        // ⚠️ A store whose mail channel is closed still gets its update pass when it has a web
        // channel and wants its web buyers mailed: the character is then an address to write
        // FROM only. Serving — reading and answering mail — needs the mail channel open.
        var stores = await db.Stores
            .Where(s => !s.IsDeleted && s.CharacterId != 0
                     && (s.Enabled || (s.WebEnabled && s.WebMailUpdates)))
            .WithListings(db)
            .ToListAsync(ct);

        if (stores.Count == 0) { StatusText = SalesText.MailStoreNoneOpen; return; }

        var handled = 0;
        var told    = 0;
        foreach (var store in stores)
        {
            ct.ThrowIfCancellationRequested();

            // Everything this store writes to its buyers, in the store's language: the words, the
            // numbers and the item names. What its owner reads — the log's detail lines, the
            // status — goes back to the app's own language through Owner.
            using var language = LanguageScope.Use(store.Language);
            await RememberBuyPlaceAsync(db, store, ct);
            if (store.Enabled) handled += await ServeAsync(db, store, ct);
            told += await NotifyAsync(db, store, ct);
        }

        StatusText = handled == 0 && told == 0
            ? Plurals.Format(SalesText.ResourceManager, nameof(SalesText.MailStoreNothingNewOther), stores.Count)
            : string.Format(SalesText.MailStorePassDone, handled, told);
    }

    /// <summary>
    /// Text for the store's owner — a log line, a status — in the app's own language, while the
    /// store is writing to its buyers in theirs.
    /// </summary>
    private static string Owner(Func<string> text)
    {
        using var _ = LanguageScope.App();
        return text();
    }

    // ── Telling the buyer when something changed ──────────────────────────────

    /// <summary>
    /// What an order line's state is, as one string, for comparison against what was last sent.
    ///
    /// <para>⚠️ The contract id is part of it. A contract being cut is the most interesting thing
    /// that happens to an order between ordering and receiving it — "go and accept it" is
    /// actionable in a way that "still on its way" is not — and without this the row would look
    /// unchanged and the buyer would never be told.</para>
    ///
    /// <para>⚠️ The units delivered and on contract are added only to an order part way there,
    /// where a second contract or an acceptance is news the rest of the string can miss. Every
    /// other order's state reads exactly as it always has: changing it would have mailed every
    /// buyer with an open order at once.</para>
    /// </summary>
    internal static string StateOf(TrackedOrder o) =>
        $"{o.Status}|{o.FulfilmentSource}|{o.EstimatedDate}|{o.LinkedContractId}"
        + (PartWay(o) ? $"|{o.UnitsDelivered}/{o.UnitsContracted}" : "");

    /// <summary>Open, with some of it delivered or only some of it on a contract.</summary>
    private static bool PartWay(TrackedOrder o) =>
        o.Status == "pending"
        && (o.UnitsDelivered > 0 || (o.UnitsContracted > 0 && o.UnitsContracted < o.Units));

    /// <summary>
    /// An expected date for anything coming off the shelf, before the state is stamped.
    ///
    /// <para>Nothing else would ever give one: only a job-sourced order gets a date, from its
    /// job, so a stock order would sit blank until a contract appeared. Blank reads as "no idea"
    /// when the truth is "as soon as somebody writes the contract". Shared with the web channel,
    /// which books orders the same way.</para>
    /// </summary>
    internal static void AutoEstimate(Store store, IEnumerable<TrackedOrder> settled)
    {
        if (!store.AutoEstimateInStock) return;

        var due = DateTimeOffset.UtcNow.AddDays(Math.Max(0, store.AutoEstimateDays))
                                .UtcDateTime.ToString("yyyy-MM-dd");

        foreach (var o in settled)
            // Only stock, and only where nothing has set one. A job's date is a real forecast
            // and must not be replaced by a guess.
            if (o.FulfilmentSource == "stock" && string.IsNullOrEmpty(o.EstimatedDate))
                o.EstimatedDate = due;
    }

    /// <summary>Still open, with nothing behind it — no stock, no job, no contract.</summary>
    private static bool Uninformative(TrackedOrder o) =>
        o.Status == "pending" && o.FulfilmentSource.Length == 0 && o.LinkedContractId is null;

    /// <summary>Whether the last thing the buyer was told named a source or a contract.</summary>
    private static bool KnewSomething(string notified)
    {
        var parts = notified.Split('|');
        return parts.Length >= 4 && (parts[1].Length > 0 || parts[3].Length > 0);
    }

    /// <summary>
    /// Mails the buyer about lines that have moved since they were last told.
    ///
    /// <para>This is the half of the feature the buyer did not ask for and gets anyway: an order
    /// placed for something out of stock sits there until a job is started for it, at which point
    /// OrderFulfilmentService attaches the job and works out a date. Nobody has to remember to
    /// pass that on.</para>
    ///
    /// <para><b>⚠️ One mail per order, not per line.</b> An order of six things whose job all
    /// started together would otherwise be six mails in one minute.</para>
    /// </summary>
    private async Task<int> NotifyAsync(AppDbContext db, Store store, CancellationToken ct)
    {
        // A buyer who said no to mail on the web site is not written to; the site keeps them posted.
        var orders = await db.TrackedOrders
            .Where(o => o.StoreId == store.Id && o.OrderRef != "" && o.BuyerId != 0 && o.MailUpdates)
            .ToListAsync(ct);
        if (orders.Count == 0) return 0;


        var changed = orders
            .Where(o => StateOf(o) != o.NotifiedState)
            // ⚠️ Never mail bad news that is only the ABSENCE of news. An order that had a
            // source and now has none has not necessarily gone backwards — far more often the
            // pass that decided it landed while the assets table was mid-refresh and saw an
            // empty hangar. Telling a buyer their in-stock order is "waiting on materials", and
            // then telling them it is ready again a minute later, is two mails about nothing.
            //
            // The marker is deliberately NOT advanced for these, so the buyer is still owed
            // whatever the last real change was. If the order genuinely is stuck with nothing
            // behind it, the next mail they get is the one that says something useful.
            .Where(o => !(Uninformative(o) && KnewSomething(o.NotifiedState)))
            .ToList();
        if (changed.Count == 0) return 0;

        var names = await TypeNamesAsync(db, store, changed.Select(o => o.TypeId).Distinct().ToList(), ct);

        var sent = 0;
        foreach (var group in changed.GroupBy(o => (o.OrderRef, o.BuyerId, o.Buyer))
                                     .Take(MaxRepliesPerPass))
        {
            // Updates yield to the same ceiling. They are worth less than an answer to a direct
            // question — nobody is waiting on one — so they stop first and resume when the
            // allowance recovers, with the marker unadvanced so nothing is lost.
            if (!budget.StoreMayUse(store.CharacterId, 1)) break;

            var lines = group.ToList();

            var sb = new StringBuilder();
            sb.Append(string.Format(StoreText.UpdateHeading, group.Key.OrderRef)).Append(Gap);
            foreach (var o in lines)
                sb.Append(o.Units.ToString("N0")).Append(" × ")
                  .Append("<a href=\"showinfo:").Append(o.TypeId).Append("\">")
                  .Append(Esc(NameOf(names, o.TypeId))).Append("</a>")
                  .Append(" — ").Append(Describe(o, store)).Append("<br>");

            var log = new StoreMail
            {
                StoreId   = store.Id,
                Direction = "out",
                PartyId   = group.Key.BuyerId,
                PartyName = group.Key.Buyer,
                Command   = "UPDATE",
                OrderRef  = group.Key.OrderRef,
            };

            var subject = string.Format(StoreText.SubjectOrder, store.Name, group.Key.OrderRef);
            var (ok, error) = await mail.SendMailAsync(
                store.CharacterId,
                Trim(subject),
                Wrap(store, sb.ToString()),
                [new EsiMailRecipientItem(group.Key.BuyerId, "character")], ct);

            log.Subject = subject;
            log.Body    = sb.ToString();
            log.Outcome = ok ? "ok" : "error";
            log.Detail  = ok ? "" : Owner(() => string.Format(SalesText.MailStoreUpdateFailed, error));
            log.At      = DateTimeOffset.UtcNow;
            db.StoreMails.Add(log);

            // ⚠️ Only marked as told when the mail actually went. A failed send that still moved
            // the marker would lose the update permanently — nothing would ever notice again,
            // because the comparison is against this field.
            if (ok)
            {
                foreach (var o in lines) o.NotifiedState = StateOf(o);
                sent++;
            }

            await db.SaveChangesAsync(ct);
        }

        db.ChangeTracker.Clear();
        return sent;
    }

    // ── One store ─────────────────────────────────────────────────────────────

    private async Task<int> ServeAsync(AppDbContext db, Store store, CancellationToken ct)
    {
        // The inbox as the ordinary mail poll left it. Deliberately not a fetch of its own: the
        // shop reads the same headers every other part of the app does, so a mail cannot be seen
        // here and be missing from the Eve Mail tool.
        // ⚠️ Inbox only — exactly the mail the Eve Mail tool files under Inbox, by the same label
        // test. Everything in the character's mailbox used to qualify, corp and alliance mail
        // included, and the shop answered a corporation announcement as though it were an order.
        // A mail addressed to the corporation is not addressed to the store.
        var incoming = await EveMailService.WithLabel(db.EsiMailHeaders.AsNoTracking(), EveMailService.InboxLabel)
            .Where(h => h.CharacterId == store.CharacterId && h.FromId != store.CharacterId)
            .Select(h => new { h.MailId, h.FromId, h.FromName, h.Subject, h.Timestamp })
            .ToListAsync(ct);

        // ⚠️ In memory: EF cannot translate a DateTimeOffset comparison on SQLite, and doing it
        // in the query throws at runtime rather than failing to compile.
        var fresh = incoming
            .Where(h => h.Timestamp >= store.ListenFrom)
            .OrderBy(h => h.Timestamp)
            .ToList();
        if (fresh.Count == 0) return 0;

        var prior = (await db.StoreMails
                .Where(m => m.StoreId == store.Id && m.Direction == "in")
                .Select(m => new { m.MailId, m.Outcome, m.Command })
                .ToListAsync(ct))
            .GroupBy(m => m.MailId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var todo = fresh.Where(h => !Handled(h.MailId)).Take(MaxRepliesPerPass).ToList();

        // ⚠️ Every mail costs three calls against char-social — read the body, send the reply,
        // mark it read — and reading the inbox costs more on top. A mailbox anyone can write to
        // is a mailbox anyone can flood, and without this a hundred junk mails would spend the
        // character's whole allowance in minutes. What breaks then is not the shop but the
        // character's mail itself, and anything else on that group.
        if (todo.Count > 0 && !budget.StoreMayUse(store.CharacterId, todo.Count * CallsPerMail))
        {
            StatusText = Owner(() => string.Format(SalesText.MailStoreHoldingOff, budget.Describe(store.CharacterId)));
            return 0;
        }

        // Whether this mail is finished with, or may be looked at again.
        bool Handled(int mailId)
        {
            if (!prior.TryGetValue(mailId, out var attempts)) return false;

            // Anything that did not end in an error is done: answered, rejected, or left for a
            // person. Only a failure is worth revisiting.
            if (attempts.Any(a => a.Outcome != "error")) return true;

            // ⚠️ Retried only where a second attempt cannot do damage. PRICES, STATUS and INFO
            // read and report; running any of them again costs one more mail. ORDER and CANCEL
            // change orders, and a retry after a reply that failed halfway would place the order
            // twice or cancel something already cancelled — so those stay one attempt, with the
            // failure on the record for a person to answer by hand.
            if (attempts.Any(a => a.Command is not ("PRICES" or "STATUS" or "INFO"))) return true;

            return attempts.Count >= MaxAttempts;
        }
        if (todo.Count == 0) return 0;

        var handled = 0;
        foreach (var header in todo)
        {
            ct.ThrowIfCancellationRequested();

            // ⚠️ A reply or a forward is part of a conversation a person is having, not an
            // order, and it is left alone — not answered with the usage page as an unrecognised
            // subject would be. Decided from the header, before the body is read: reading it
            // would spend a char-social call on a mail we are not going to act on. Recorded so
            // the next pass does not look at it again.
            if (IsConversation(header.Subject))
            {
                db.StoreMails.Add(new StoreMail
                {
                    StoreId   = store.Id,
                    Direction = "in",
                    MailId    = header.MailId,
                    PartyId   = header.FromId,
                    PartyName = header.FromName,
                    Subject   = header.Subject ?? "",
                    At        = header.Timestamp,
                    Outcome   = "ignored",
                    Detail    = Owner(() => SalesText.MailStoreConversation),
                });
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                handled++;
                continue;
            }

            var body = "";
            // ⚠️ RAW. The order parser reads links out of the markup, and the stripped version
            // has already thrown every one of them away.
            try { body = await mail.GetRawBodyAsync(store.CharacterId, header.MailId, ct); }
            catch { /* an unreadable body is still a mail we must record and not retry forever */ }

            var log = new StoreMail
            {
                StoreId   = store.Id,
                Direction = "in",
                MailId    = header.MailId,
                PartyId   = header.FromId,
                PartyName = header.FromName,
                Subject   = header.Subject ?? "",
                Body      = body ?? "",
                At        = header.Timestamp,
            };

            // ⚠️ Every answer this service gives is scoped to the sender — whose orders to list,
            // whose order may be cancelled — and the sender is header.FromId. A mail arriving
            // without one would make every such mail the SAME party, so one unidentified sender
            // could read and cancel what another had ordered. ESI marks from_id required and
            // this should never fire; it is here because the check is one line and the thing it
            // guards is the whole authorisation model.
            if (log.PartyId <= 0)
            {
                log.Outcome = "rejected";
                log.Detail  = Owner(() => SalesText.MailStoreNoSender);
                db.StoreMails.Add(log);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                handled++;
                continue;
            }

            try
            {
                await HandleAsync(db, store, log, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log.Outcome = "error";
                log.Detail  = ex.Message;
                errorLogger.Log(nameof(StoreMailService), $"store {store.Id} mail {header.MailId}", ex);
            }

            // ⚠️ Recorded whatever happened, including a failure. Without the row the next pass
            // reads the same mail again, and a mail that fails halfway — reply sent, order not
            // written — would be replied to over and over.
            db.StoreMails.Add(log);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            // ⚠️ Marked read only once the row is safely written. The unread flag is the shop
            // owner's own view of its inbox, and marking first would leave a mail that looks
            // dealt with after a crash that lost the record of dealing with it.
            //
            // Failure here is not worth reporting: the mail was answered, and an unread flag that
            // did not clear is a cosmetic difference in a mailbox nobody reads by hand.
            try { await mail.MarkReadAsync(store.CharacterId, header.MailId, ct); }
            catch (OperationCanceledException) { throw; }
            catch { }

            handled++;
        }

        return handled;
    }

    /// <summary>Works out what one mail asked for and does it, filling in the log row.</summary>
    private async Task HandleAsync(AppDbContext db, Store store, StoreMail log, CancellationToken ct)
    {
        var command = ParseCommand(log.Subject);
        log.Command = command;

        // ⚠️ The allow list is checked before anything is said back, including help. A shop that
        // explained itself to anyone who wrote in would be answering strangers, and the whole
        // point of the list is deciding who gets served.
        if (!await IsAllowedAsync(db, store, log.PartyId, ct))
        {
            log.Outcome = "rejected";
            log.Detail  = Owner(() => SalesText.MailStoreNotOnList);
            return;
        }

        if (command.Length == 0)
        {
            // Someone entitled to order wrote in and did not use a keyword. Most of that will be
            // ordinary conversation, so this answers with the usage once and then stays quiet —
            // a shop that replied to every message would be arguing with its own customers.
            if (await ToldRecentlyAsync(db, store, log.PartyId, ct))
            {
                log.Outcome = "unknown";
                log.Detail  = Owner(() => SalesText.MailStoreNoKeywordAlreadyTold);
                return;
            }

            log.Command = "HELP";
            log.Detail  = Owner(() => SalesText.MailStoreNoKeyword);
            await ReplyAsync(store, log, string.Format(StoreText.HowToOrder, store.Name),
                StoreText.NotRecognised + Gap + await UsageAsync(db, store, ct), ct);
            return;
        }

        switch (command)
        {
            case "PRICES": await PricesAsync(db, store, log, ct); break;
            case "ORDER":  await OrderAsync(db, store, log, ct); break;
            case "SELL":   await OrderAsync(db, store, log, ct, buying: true); break;
            case "STATUS": await StatusAsync(db, store, log, ct); break;
            case "CANCEL": await CancelAsync(db, store, log, ct); break;
            case "INFO":  await InfoAsync(db, store, log, ct); break;
            case "HELP":
                await ReplyAsync(store, log, string.Format(StoreText.HowToOrder, store.Name),
                                 await UsageAsync(db, store, ct), ct);
                break;
        }
    }

    /// <summary>
    /// How to use the shop, in the shop's own words.
    ///
    /// <para>One place, so the answer to HELP and the answer to a mail that could not be read are
    /// the same words — a buyer told two different things about the same commands has been given
    /// a reason to doubt both.</para>
    /// </summary>
    /// <summary>
    /// Answers INFO with whatever the store has written about itself.
    ///
    /// <para>Falls back to the usage message when nothing has been written. INFO answered with
    /// the usage before this command existed, and a store that has not filled the box in should
    /// not start replying with an empty mail because the word was given its own meaning.</para>
    /// </summary>
    private async Task InfoAsync(AppDbContext db, Store store, StoreMail log, CancellationToken ct)
    {
        if (!HasInfo(store))
        {
            log.Detail = Owner(() => SalesText.MailStoreNoInfo);
            await ReplyAsync(store, log, string.Format(StoreText.HowToOrder, store.Name),
                             await UsageAsync(db, store, ct), ct);
            return;
        }

        await ReplyAsync(store, log, string.Format(StoreText.SubjectAbout, store.Name), AsBreaks(store.Info), ct);
    }

    /// <summary>
    /// Whether this store has anything to say about itself.
    ///
    /// <para>⚠️ Trimmed. A box holding spaces or a single blank line is empty in every way that
    /// matters, and offering INFO on the command list for it advertises a command that answers
    /// with nothing.</para>
    /// </summary>
    private static bool HasInfo(Store store) => store.Info.Trim().Length > 0;

    /// <summary>The store's own usage text when it has written one; otherwise the stock one, its
    /// example items named in the store's language.</summary>
    private static async Task<string> UsageAsync(AppDbContext db, Store store, CancellationToken ct) =>
        store.UseCustomUsage && store.CustomUsage.Trim().Length > 0
            ? AsBreaks(store.CustomUsage)
            : DefaultUsage(store, await ExampleNamesAsync(db, store.Language, ct),
                           buys: (await StorePostings.ListAsync(db, store, ct)).Any(l => l.IsBuy));

    /// <summary>The stock usage's two example items, whose links a buyer is shown how to drag.</summary>
    private const int ArchonId = 23757, NidhoggurId = 24483;

    /// <summary>
    /// The names of the stock usage's example items in <paramref name="language"/>, an interface
    /// code, or the interface's own for an empty one — for <see cref="DefaultUsage"/>. Holds only
    /// names that differ from the English: empty in English.
    /// </summary>
    public static Task<IReadOnlyDictionary<long, string>> ExampleNamesAsync(
        AppDbContext db, string? language, CancellationToken ct = default) =>
        SdeNames.InLanguageAsync(db, language, SdeNameKind.Type, [ArchonId, NidhoggurId], ct);

    private static string ExampleName(IReadOnlyDictionary<long, string>? names, int typeId, string english) =>
        names is not null && names.TryGetValue(typeId, out var name) ? name : english;

    /// <summary>
    /// Turns the newlines somebody typed into the breaks EVE draws.
    ///
    /// <para>⚠️ EVE's renderer does not draw a newline as a line break — it draws nothing, and
    /// the lines run together. Every other free-text field in this app converts on the way out
    /// for the same reason; this one does it so the message can be WRITTEN as text rather than
    /// as a wall of tags.</para>
    ///
    /// <para>An existing <c>&lt;br&gt;</c> is left alone, so a message pasted from somewhere that
    /// already carries them is not doubled.</para>
    /// </summary>
    private static string AsBreaks(string s) =>
        s.Replace("\r\n", "\n").Replace("\n", Br);

    /// <summary>
    /// The stock message as something to edit: the same words with the breaks turned back into
    /// real newlines.
    ///
    /// <para>⚠️ For the Stores screen only. A usage message is prose, and prose in a text box
    /// with <c>&lt;br&gt;</c> at the end of every line is prose nobody will edit twice.</para>
    /// </summary>
    /// <param name="names">The example items' names in the store's language
    /// (<see cref="ExampleNamesAsync"/>); null for their English names.</param>
    /// <param name="buys">The store has a Buy listing, and SELL is explained.</param>
    public static string DefaultUsageForEditing(Store store, IReadOnlyDictionary<long, string>? names = null,
                                                bool buys = false)
    {
        // In the store's language, as buyers will receive it: this is the text the owner starts
        // editing from, and what goes out while they have not.
        using var language = LanguageScope.Use(store.Language);
        return Breaks.Replace(DefaultUsage(store, names, buys), "\n");
    }

    /// <summary>
    /// The stock explanation, and the starting point for a store that wants its own.
    ///
    /// <para>⚠️ Public so the Stores screen can put it in the box before anyone edits it. Writing
    /// a usage message from an empty field means rebuilding the markup, the links and the command
    /// list from nothing; starting from this means changing the parts that do not apply.</para>
    ///
    /// <para>In the language of the scope it is called in: a store's, or the app's.</para>
    /// </summary>
    /// <param name="names">The example items' names in that language
    /// (<see cref="ExampleNamesAsync"/>); null, or a name missing, for the English.</param>
    /// <param name="buys">The store has a Buy listing, and SELL is explained.</param>
    public static string DefaultUsage(Store store, IReadOnlyDictionary<long, string>? names = null,
                                      bool buys = false)
    {
        // The examples named as this store's buyers see their items, in the price list and in their
        // own client. ⚠️ The command words stay English whatever the language: they are what the
        // subject is read for.
        var archon    = Esc(ExampleName(names, ArchonId, "Archon"));
        var nidhoggur = Esc(ExampleName(names, NidhoggurId, "Nidhoggur"));

        return
        Head(string.Format(StoreText.HowToOrder, store.Name)) +

        StoreText.UsageSubjectWord + Gap +

        Cmd("PRICES") + StoreText.UsagePrices + Br + Gap +

        Cmd("ORDER") + StoreText.UsageOrder + Br +
        // ⚠️ Dragging is offered first because it is the thing that cannot go wrong: the link
        // carries the item's id, so there is nothing to spell and nothing to match.
        StoreText.UsageDragIn + Br +
        // ⚠️ Real links, not "[Archon]". The bracketed form was meant to picture a dragged item
        // and instead looked like syntax — someone would reasonably have typed the brackets.
        // These render exactly as a dragged one does, because they are the same thing.
        Ind + Item(ArchonId, archon) + " x2" + Br +
        Ind + Item(NidhoggurId, nidhoggur) + Br +
        Dim(StoreText.UsageTyping) + Br +
        Eg($"{archon} x2     {archon} 2     {archon}") + Br + Gap +

        // ⚠️ Part of ORDER, not a footnote. It sat under the rule at the bottom, below HELP,
        // where it read as a general remark about the store — but it is an instruction about
        // one command, and it only means anything while somebody is writing an order.
        Ind + StoreText.UsageSomeoneElse + Gap +

        // Only for a store that buys: a command for a list nobody was sent is noise.
        (buys
            ? Cmd("SELL") + StoreText.UsageSell + Br +
              Dim(StoreText.UsageSellContract) + Br +
              Eg($"SELL     {archon} x2") + Gap
            : "") +

        Cmd("STATUS") + StoreText.UsageStatus + Br +
        Dim(StoreText.UsageStatusNoReference) + Br +
        Dim(StoreText.UsageStatusOneOrder) + Br +
        Eg("STATUS 3FVPA9") + Gap +

        Cmd("CANCEL") + StoreText.UsageCancel + Br +
        // ⚠️ Says WHERE the reference goes. "It needs its reference" left the reader to guess
        // between the subject and the body, and a cancel that silently matches nothing is the
        // worst kind of guess to get wrong.
        Dim(StoreText.UsageCancelReference) + Br +
        Eg("CANCEL 3FVPA9") + Gap +

        // ⚠️ Listed only when the store has written something. A command that answers with an
        // empty mail is worse than one nobody was told about.
        (HasInfo(store) ? Cmd("INFO") + StoreText.UsageInfo + Gap : "") +

        Cmd("HELP") + StoreText.UsageHelp + Gap +

        Rule + Gap +

        Dim(string.Format(StoreText.UsagePricesNote, store.Name));
    }

    // ── Mail styling ──────────────────────────────────────────────────────────
    //
    // ⚠️ What EVE actually renders, established by testing rather than assumed: <b>, <i>, <u>,
    // <br>, <font size> and <font color>, plus showinfo links. NOT <ul>/<li>, NOT <table>, NOT
    // <strong>, and NOT HTML entities of any kind — those are drawn rather than decoded. EVE's
    // own composer offers bold, underline, colour, size and url, which is the same list from the
    // other direction.
    //
    // Whitespace is NOT collapsed, so plain spaces indent.

    private const string Br  = "<br>";
    private const string Gap = "<br><br>";

    /// <summary>Muted grey, for the asides — the sentence under a command rather than the
    /// command.</summary>
    private static string Dim(string s) => $"<font color=\"#ff8a8a99\">{s}</font>";

    /// <summary>Bad news in a message that is otherwise good news, so it cannot be skimmed past.</summary>
    private static string Warn(string s) => $"<font color=\"#ffc85a5a\"><b>{s}</b></font>";

    /// <summary>The shop's own line at the top, a size up so the mail opens with its name.</summary>
    private static string Head(string s) =>
        $"<font size=\"16\" color=\"#ffc8a84b\"><b>{s}</b></font>{Gap}";

    /// <summary>A command word: the thing a reader is scanning for, so it gets the weight.</summary>
    private static string Cmd(string s) =>
        $"<font color=\"#ffc8a84b\"><b>{s}</b></font> — ";

    /// <summary>An example line, indented and in a colour that says "this is literal".</summary>
    private static string Eg(string s) => $"    <font color=\"#ff4ac8a8\">{s}</font>";

    private static string Rule => Dim("————————————————————");

    /// <summary>An item link, exactly as EVE writes one when an item is dragged in.</summary>
    private static string Item(int typeId, string name) =>
        $"<a href=\"showinfo:{typeId}\">{name}</a>";
    /// <summary>
    /// Whether this sender has already been sent the usage lately.
    ///
    /// <para>⚠️ What stops a conversation becoming a loop. Without it, someone replying "thanks"
    /// to a help mail gets another help mail, and answers that one too.</para>
    /// </summary>
    private static async Task<bool> ToldRecentlyAsync(
        AppDbContext db, Store store, long partyId, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow - HelpSilence;

        // ⚠️ In memory: EF cannot translate a DateTimeOffset comparison on SQLite, and putting it
        // in the query throws at runtime rather than failing to compile.
        var sent = await db.StoreMails
            .Where(m => m.StoreId == store.Id && m.Direction == "out"
                     && m.PartyId == partyId && m.Command == "HELP")
            .Select(m => m.At)
            .ToListAsync(ct);

        return sent.Any(at => at >= since);
    }

    // ── Who may be served ─────────────────────────────────────────────────────

    /// <summary>
    /// Whether this sender may be served.
    ///
    /// <para>⚠️ Affiliation is fetched fresh rather than read from
    /// <c>CharacterAffiliations</c>. That cache never expires by design — for reading old intel
    /// the corp somebody used to be in is as good as the one they are in now — but this is an
    /// authorisation decision, and a stale row would serve someone who left the corporation
    /// months ago, or refuse someone who just joined.</para>
    /// </summary>
    // The one rule, shared with the web channel: see StoreSenderPolicy.
    private Task<bool> IsAllowedAsync(AppDbContext db, Store store, long senderId, CancellationToken ct) =>
        StoreSenderPolicy.IsAllowedAsync(db, esi, store, senderId, ct);

    // ── PRICES ────────────────────────────────────────────────────────────────

    /// <summary>
    /// How big this store's price list is, and how many mails it would take.
    ///
    /// <para>For the store screen, so the size is visible while the posting is being edited
    /// rather than discovered when a buyer gets two mails. Measured through the same pagination
    /// the send uses.</para>
    /// </summary>
    /// <returns>Null when the store has no posting, or the posting renders to nothing.</returns>
    public async Task<PriceListSize?> MeasurePriceListAsync(Store store, CancellationToken ct = default)
    {
        // In the store's language: the same list weighs two to three times as much in Cyrillic, or
        // in Chinese, Japanese and Korean. Measured in the scope it is sent in, so what this
        // predicts is what goes out.
        using var language = LanguageScope.Use(store.Language);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Every listing is its own run of mails: the heaviest is the one measured against the
        // limit, and the mails are all of them together.
        int? heaviest = null;
        var mails = 0;
        var rendered = 0;
        await RememberBuyPlaceAsync(db, store, ct);
        foreach (var listing in await StorePostings.ListAsync(db, store, ct))
        {
            var blocks = await postings.RenderAsync(listing.PostingId, "EVE Mail", ct, language: store.Language,
                                                    buying: listing.IsBuy);
            if (blocks.Count == 0) continue;

            var body = ListingBlocks(listing, blocks, store);

            // What one mail would weigh, wrapper included — the number to compare against the
            // limit, because the limit applies to the body as sent, not to the posting on its own.
            heaviest = Math.Max(heaviest ?? 0, Weigh(Wrap(store, string.Concat(body))));
            mails   += Paginate(store, "", body).Count;
            rendered++;
        }
        if (heaviest is not int whole) return null;

        // ⚠️ Reported against what a mail can carry, not the raw ceiling. Quoting the ceiling
        // would tell someone they have 300 bytes of room that the heading is going to spend.
        return new PriceListSize(whole, UsableBodyBytes, mails, rendered);
    }

    /// <summary>A listing's blocks as mailed: a Buy listing opens by saying what it is, and where
    /// its contracts are made when the store says.</summary>
    private static List<string> ListingBlocks(StorePosting listing, IReadOnlyList<RenderedPost> blocks, Store store)
    {
        var body = PriceListBlocks(blocks);
        if (listing.IsBuy)
            body.Insert(0, Dim(BuyPlace(store) is { Length: > 0 } place
                               ? StoreText.BuyListIntro + " " + string.Format(StoreText.BuyListAt, Esc(place))
                               : StoreText.BuyListIntro) + Gap);
        return body;
    }

    // ── Where a Buy listing's contracts are made ─────────────────────────────

    /// <summary>
    /// Each store's contract place as its buyers read it, remembered for the pass that writes to
    /// them. ⚠️ SDE names do not follow LanguageScope (see there): an NPC station has to be looked
    /// up in the store's language, and the sentences that name it are static and synchronous, so
    /// the pass looks it up on the way in and they read it here.
    /// </summary>
    private static readonly ConcurrentDictionary<int, List<string>> BuyPlaces = new();

    private static async Task RememberBuyPlaceAsync(AppDbContext db, Store store, CancellationToken ct)
    {
        var places = await BuyPlacesInLanguageAsync(db, store, ct);
        if (places.Count == 0) BuyPlaces.TryRemove(store.Id, out _);
        else BuyPlaces[store.Id] = [.. places.Select(p => p.Name)];
    }

    /// <summary>
    /// The places, as one phrase — "A", "A or B", "A, B or C" — or "" when the store names none.
    /// English if the pass did not look them up. Joined here rather than when they are looked up,
    /// because this is read inside the store's language and the joining words are its own.
    /// </summary>
    private static string BuyPlace(Store store)
    {
        var names = BuyPlaces.TryGetValue(store.Id, out var looked) ? looked
                  : StoreBuyLocations.Of(store).Select(p => p.Name).ToList();
        return StoreBuyLocations.Phrase(names);
    }

    /// <summary>The store's contract places in the store's language, in its order: an NPC station
    /// as its buyers' client names it, a structure by its own name.</summary>
    internal static async Task<List<BuyLocation>> BuyPlacesInLanguageAsync(AppDbContext db, Store store, CancellationToken ct)
    {
        var places = StoreBuyLocations.Of(store);
        if (places.Count == 0) return places;
        var names = await SdeNames.InLanguageAsync(db, store.Language, SdeNameKind.Station, places.Select(p => p.Id), ct);
        return [.. places.Select(p => p with { Name = names.GetValueOrDefault(p.Id) ?? p.Name })];
    }

    private static List<string> PriceListBlocks(IReadOnlyList<RenderedPost> blocks) =>
        blocks.Select(b => b.Text).Where(t => t.Length > 0)
              .Select((t, i) => i == 0 ? t : "<br><br>" + t)
              .ToList();

    private async Task PricesAsync(AppDbContext db, Store store, StoreMail log, CancellationToken ct)
    {
        var listings = await StorePostings.ListAsync(db, store, ct);
        var titles   = await ListingTitlesAsync(db, listings, ct);

        // Each listing its own mail, or run of mails, in the store's order — what the site shows
        // as a tab each. One store with one Sell listing sends exactly what it always did.
        var sent = 0;
        foreach (var listing in listings)
        {
            // With a purchase limit, the list this reader gets marks what they may not order any
            // more — the rows the site greys out for them, dimmed here with the reason beside
            // them. Sell listings only: the limit is on what is taken from the shelf.
            IReadOnlySet<int>? blocked = null;
            if (store.LimitEnabled && !listing.IsBuy)
            {
                var typeIds = await (
                        from i in db.SalePostingItems.AsNoTracking()
                        join s in db.SalePostingSections.AsNoTracking() on i.SectionId equals s.Id
                        where s.PostingId == listing.PostingId
                        select i.TypeId)
                    .Distinct().ToListAsync(ct);
                blocked = await PurchaseLimit.BlockedAsync(db, store, log.PartyId, typeIds, ct);
            }

            var blocks = await postings.RenderAsync(listing.PostingId, "EVE Mail", ct, blocked, store.Language,
                                                    buying: listing.IsBuy,
                                                    needs: listing.CapsAtNeed ? ids => needs.NeedsAsync(store.Id, ids, ct) : null);
            if (blocks.Count == 0) continue;

            // Every block, in order, in as few mails as it takes. They exist as separate posts
            // because Slack wants a parent message with detail in a thread; EVE mail has no
            // threading, so sending them as separate mails would put three unrelated-looking
            // messages in the buyer's inbox.
            //
            // ⚠️ Sent through the splitter rather than as one body. A price list grows with the
            // stock behind it, and one that outgrows the limit is refused whole — the buyer asks
            // for prices and gets nothing back.
            var subject = listings.Count == 1 && !listing.IsBuy && listing.Title.Length == 0
                ? string.Format(StoreText.SubjectPriceList, store.Name)
                : string.Format(StoreText.SubjectListing, store.Name, titles.GetValueOrDefault(listing.PostingId, ""));
            await ReplyInPartsAsync(store, log, subject, "", ListingBlocks(listing, blocks, store), ct);
            sent++;
        }

        if (sent == 0)
        {
            log.Outcome = "error";
            log.Detail  = Owner(() => SalesText.MailStorePostingEmpty);
        }
    }

    /// <summary>
    /// What each listing is headed, by posting id: the title the store gave it, or the posting's
    /// own name — and a Buy listing with neither says that it is one.
    /// </summary>
    private static async Task<Dictionary<int, string>> ListingTitlesAsync(
        AppDbContext db, List<StorePosting> listings, CancellationToken ct)
    {
        var ids   = listings.Select(l => l.PostingId).ToList();
        var names = await db.SalePostings.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var titles = new Dictionary<int, string>();
        foreach (var l in listings)
            titles.TryAdd(l.PostingId,
                l.Title.Length > 0 ? l.Title
                : names.GetValueOrDefault(l.PostingId) is { Length: > 0 } n ? n
                : l.IsBuy ? StoreText.BuyListTitle : StoreText.SellListTitle);
        return titles;
    }

    /// <summary>
    /// Everything one side of a store lists, for reading an order against: by name and by type,
    /// with the listing each item came from. An item listed twice is the first listing's.
    /// </summary>
    private sealed record Catalogue(
        Dictionary<string, PostingItemView> ByName,
        Dictionary<int, PostingItemView>    ByTypeId,
        Dictionary<int, int>                PostingOf);

    /// <summary>The Sell listings' catalogue, or the Buy listings' with <paramref name="buying"/>;
    /// null when that side has none, or nothing in them.</summary>
    private async Task<Catalogue?> CatalogueAsync(
        AppDbContext db, Store store, List<StorePosting> listings, bool buying, CancellationToken ct)
    {
        var byTypeId  = new Dictionary<int, PostingItemView>();
        var postingOf = new Dictionary<int, int>();
        var any       = false;
        foreach (var listing in listings.Where(l => l.IsBuy == buying))
        {
            var view = await postings.BuildViewAsync(listing.PostingId, ct, store.Language, buying);
            if (view is null) continue;
            any = true;
            foreach (var item in view.Sections.SelectMany(s => s.Items))
                if (byTypeId.TryAdd(item.TypeId, item)) postingOf[item.TypeId] = listing.PostingId;
        }
        if (!any) return null;

        // The catalogue is the postings: what they quote is what can be bought. Indexed both
        // ways — by type id for a dragged link, which is exact, and by name for anyone who types.
        // A name override is included because that is what the buyer was shown, so that is what
        // they will write back; so is the name in the store's language, the one the list printed.
        var byName = new Dictionary<string, PostingItemView>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in byTypeId.Values)
        {
            byName[item.TypeName] = item;
            byName.TryAdd(item.Shown, item);
            if (!string.IsNullOrWhiteSpace(item.NameOverride)) byName[item.NameOverride!] = item;
        }

        // And in every language the game client speaks: a buyer may type a name as their own
        // client shows it, whatever language the store writes in. After the rest, so an English
        // or chosen name another language happens to share keeps its item.
        var ids = byTypeId.Keys.Select(id => (long)id).ToList();
        foreach (var n in await db.SdeNames.AsNoTracking()
                     .Where(n => n.Kind == SdeNameKind.Type && ids.Contains(n.Id))
                     .Select(n => new { n.Id, n.Name })
                     .ToListAsync(ct))
            if (byTypeId.TryGetValue((int)n.Id, out var item)) byName.TryAdd(n.Name, item);
        AddFoldedNames(byName);

        return new Catalogue(byName, byTypeId, postingOf);
    }

    /// <summary>
    /// For words an order could not place: the ones the store's other side lists, said as the
    /// command that would have taken them — SELL for an item it buys, ORDER for one it sells.
    /// </summary>
    private async Task<string> OtherSideHintAsync(
        AppDbContext db, Store store, List<StorePosting> listings, bool buying, List<string> unknown,
        CancellationToken ct)
    {
        if (unknown.Count == 0 || listings.All(l => l.IsBuy == buying)) return "";
        var other = await CatalogueAsync(db, store, listings, !buying, ct);
        if (other is null) return "";

        var found = unknown
            .Where(u => other.ByName.ContainsKey(u) || other.ByName.ContainsKey(Fold(u)))
            .ToList();
        return found.Count == 0 ? ""
            : Dim(string.Format(buying ? StoreText.HintUseOrder : StoreText.HintUseSell,
                                Esc(string.Join(", ", found)))) + Gap;
    }

    // ── ORDER ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// ORDER, against the store's Sell listings — or, <paramref name="buying"/>, SELL against its
    /// Buy listings: the same reading of the body, the same booking, and a reply that tells a
    /// seller what contract to make rather than what is coming to them.
    /// </summary>
    private async Task OrderAsync(AppDbContext db, Store store, StoreMail log, CancellationToken ct, bool buying = false)
    {
        var listings  = await StorePostings.ListAsync(db, store, ct);
        var catalogue = await CatalogueAsync(db, store, listings, buying, ct);
        if (catalogue is null)
        {
            if (!buying)
            {
                log.Outcome = "error";
                log.Detail  = Owner(() => SalesText.MailStoreNoPosting);
                return;
            }

            // Mailed SELL at a store that buys nothing: said, with how the store is used.
            log.Outcome = "rejected";
            log.Detail  = Owner(() => SalesText.MailStoreNoBuyListing);
            await ReplyAsync(store, log, string.Format(StoreText.SubjectOfferNotTaken, store.Name),
                StoreText.NotBuying + Gap + await UsageAsync(db, store, ct), ct);
            return;
        }

        // ⚠️ A Buy listing is filled by a contract made out to the entity the store names. With
        // none named there is nothing to tell the seller to do, and an offer taken anyway would
        // sit open with no contract that could ever match it.
        if (buying && store.BuyAssigneeId == 0)
        {
            log.Outcome = "rejected";
            log.Detail  = Owner(() => SalesText.MailStoreNoBuyAssignee);
            await ReplyAsync(store, log, string.Format(StoreText.SubjectOfferNotTaken, store.Name),
                StoreText.OffersClosed, ct);
            return;
        }

        var (byName, byTypeId, postingOf) = catalogue;
        var parsed = ParseOrder(log.Body, byName, byTypeId);

        // Words the other side lists, with the command that would have taken them.
        var hint = await OtherSideHintAsync(db, store, listings, buying, parsed.Unknown, ct);

        if (parsed.Lines.Count == 0)
        {
            log.Outcome = "rejected";
            log.Detail  = Owner(() => parsed.Unknown.Count > 0
                ? string.Format(SalesText.MailStoreNothingRecognised, string.Join(", ", parsed.Unknown))
                : SalesText.MailStoreNoOrderLines);
            await ReplyAsync(store, log,
                string.Format(buying ? StoreText.SubjectOfferNotUnderstood : StoreText.SubjectOrderNotUnderstood, store.Name),
                (buying ? StoreText.NothingMatchedBuying : StoreText.NothingMatched) + Gap +
                (parsed.Unknown.Count > 0
                    ? Warn(string.Format(StoreText.NotFound, Esc(string.Join(", ", parsed.Unknown)))) + Gap
                    : "") +
                hint +
                await UsageAsync(db, store, ct), ct);
            return;
        }

        // The store's purchase limit — the same check the site makes before it asks and the web
        // sync makes when it books. An order by mail that would take the buyer past it is turned
        // down, with the sum that says why and the rule itself. Not on an offer to sell: the
        // limit is on what a buyer takes from the shelf.
        if (!buying && store.LimitEnabled
            && await PurchaseLimit.OverLimitAsync(db, store, log.PartyId,
                   parsed.Lines.Select(l => (l.Item.TypeId, l.Units)).ToList(), ct) is { } over)
        {
            // The buyer is told with the item as their list names it; the owner's log keeps the
            // English name it always had.
            log.Outcome = "rejected";
            log.Detail  = Owner(() => over.Words(byTypeId[over.TypeId].TypeName));
            await ReplyAsync(store, log, string.Format(StoreText.SubjectOrderOverLimit, store.Name),
                StoreText.OverLimitNotTaken + Gap +
                Warn(Esc(over.Words(byTypeId[over.TypeId].Shown))) + Gap +
                Esc(PurchaseLimit.Describe(store)) + Gap +
                await UsageAsync(db, store, ct), ct);
            return;
        }

        // A Buy listing that takes only what is still needed, as the site does: an offer for
        // more than is left, or for something no longer wanted, is turned down with how much is.
        if (buying)
        {
            var capped = listings.Where(l => l.CapsAtNeed).Select(l => l.PostingId).ToHashSet();
            var cappedLines = parsed.Lines.Where(l => capped.Contains(postingOf.GetValueOrDefault(l.Item.TypeId))).ToList();
            if (cappedLines.Count > 0)
            {
                var need = await needs.NeedsAsync(store.Id, [.. cappedLines.Select(l => l.Item.TypeId).Distinct()], ct);
                var overNeed = cappedLines
                    .GroupBy(l => l.Item.TypeId)
                    .Select(g => (Item: g.First().Item, Units: g.Sum(l => l.Units), Left: need[g.Key].Needed))
                    .FirstOrDefault(x => x.Units > x.Left);
                if (overNeed.Item is not null)
                {
                    string Words(string name) => overNeed.Left <= 0
                        ? string.Format(StoreText.OfferNotNeeded, name)
                        : Plurals.Format(StoreText.ResourceManager, nameof(StoreText.OfferOverNeedOther), overNeed.Left, overNeed.Units, name);
                    log.Outcome = "rejected";
                    log.Detail  = Owner(() => Words(overNeed.Item.TypeName));
                    await ReplyAsync(store, log, string.Format(StoreText.SubjectOfferNotTaken, store.Name),
                        Warn(Esc(Words(overNeed.Item.Shown))) + Gap +
                        await UsageAsync(db, store, ct), ct);
                    return;
                }
            }
        }

        var reference = await OrderReference.NewAsync(db, ct);
        var now       = DateTimeOffset.UtcNow;

        // Who the contract goes to. A dragged link carries the id, so there is no name to
        // resolve and nothing to guess between a character and a corporation.
        //
        // ⚠️ Defaults to whoever sent the mail, so every store order names a recipient. "Nobody
        // named means the buyer" was a rule held in this code and nowhere else — the Order
        // Tracker showed a blank, and whoever came to fill the order had to know the convention
        // to read it. Writing the sender in says the same thing where it can be seen.
        //
        // ⚠️ Not on an offer. Its contract comes FROM the seller, so nobody is named unless they
        // dragged someone in — an alt or their corporation the contract will come from instead,
        // which the match then accepts as the issuer too.
        var toId   = parsed.ContractTo?.EntityId  ?? (buying ? 0 : log.PartyId);
        var toName = parsed.ContractTo?.Text      ?? (buying ? "" : log.PartyName);
        var toKind = parsed.ContractTo?.EntityKind ?? (buying ? "" : "character");

        var created = new List<TrackedOrder>();
        foreach (var (item, units) in parsed.Lines)
        {
            var order = new TrackedOrder
            {
                TypeId    = item.TypeId,
                Units     = (int)units,
                Buyer     = log.PartyName,
                BuyerId   = log.PartyId,
                BuyerType = "character",
                // ⚠️ The price quoted, times the units — not a price looked up when the order is
                // filled. The buyer agreed to what the list said at the moment they wrote, and
                // the list moves with the market.
                //
                // Rounded to the precision it is quoted at, so the record says the same number
                // the buyer was shown. Storing 3,705,101,922.94 against a quote of "3.71B" is
                // two figures for one agreement, and only one of them was ever visible to them.
                //
                // ⚠️ The UNIT is rounded and then multiplied, not the other way round. Rounding
                // the total independently gave a line that failed its own arithmetic: two
                // Phoenix at a quoted 3,720,000,000 each came to 7,450,000,000, because the
                // total was rounded from the raw figure rather than from the price shown. The
                // buyer can multiply.
                PurchasePrice = MarketFmt.RoundToDisplay(item.SalePrice ?? 0) * units,
                Status        = "pending",
                StoreId       = store.Id,
                OrderRef      = reference,
                NotifiedState = "pending||",
                ContractToId   = toId,
                ContractToName = toName,
                ContractToType = toKind,
                Side          = buying ? StorePosting.Buy : StorePosting.Sell,
                PostingId     = postingOf.GetValueOrDefault(item.TypeId),
                CreatedAt     = now,
            };
            db.TrackedOrders.Add(order);
            created.Add(order);
        }

        await db.SaveChangesAsync(ct);

        // ⚠️ After the save, because the rows need their ids. Applied here rather than left to
        // whoever looks at the order later: a shop that IS a programme should tag its own orders,
        // and a tag remembered by hand is a tag missing from a report.
        await labels.ApplyStoreLabelsAsync(db, store.OrderLabels, created.Select(o => o.Id), ct);

        db.ChangeTracker.Clear();

        log.OrderRef = reference;

        // ⚠️ Worked out before the confirmation is written, not after. The buyer's first question
        // is "when", and an answer of "we will let you know" when the item is on the shelf is a
        // worse answer than the truth. This is the same pass that runs every five minutes; asking
        // for it now just means the reply can say what it found.
        // ⚠️ In the app's language, not the store's: the pass is the app's, and its status and
        // whatever it sets off are read by the owner.
        try { using (LanguageScope.App()) await fulfilment.RunOnceAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { errorLogger.Log(nameof(StoreMailService), "fulfilment after order", ex); }

        var settled = await db.TrackedOrders
            .Where(o => o.OrderRef == reference)
            .ToListAsync(ct);

        // ⚠️ Marked as told with what the confirmation is ABOUT to say, not with what was true a
        // moment ago. NotifiedState was being stamped at creation, before the fulfilment pass
        // ran — so an order filled from stock had its confirmation say "in stock and reserved",
        // and then the update sweep found the row disagreeing with the marker and sent a second
        // mail a minute later saying "ready now". Two mails, one event, and the second one added
        // nothing.
        // ⚠️ An expected date for anything coming off the shelf, before the state is stamped.
        // Nothing else would ever give one: only a job-sourced order gets a date, from its job,
        // so a stock order would sit blank until a contract appeared. Blank reads as "no idea"
        // when the truth is "as soon as somebody writes the contract".
        AutoEstimate(store, settled);

        foreach (var o in settled) o.NotifiedState = StateOf(o);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var byType = settled.ToDictionary(o => o.TypeId);

        // Summed from the ROUNDED line prices, so the total is what the lines add up to. Summing
        // the raw figures and rounding once at the end gives a total that does not match its own
        // arithmetic, which is the sort of thing a buyer checks.
        var total = created.Sum(o => o.PurchasePrice);

        var sb = new StringBuilder();
        sb.Append(Head(string.Format(buying ? StoreText.OfferReceived : StoreText.OrderReceived, reference)));

        foreach (var (item, units) in parsed.Lines)
        {
            var line = byType.GetValueOrDefault(item.TypeId);

            // ⚠️ Total first, unit price after in brackets. The totals are what a reader scans
            // down and adds up, so they belong in one column; putting the unit price between the
            // name and the total pushed every total to a different place on the line.
            sb.Append("<b>").Append(units.ToString("N0")).Append(" × ").Append("</b>")
              .Append(Link(item))
              .Append(" — <b>").Append(Isk(line?.PurchasePrice ?? 0)).Append("</b>");

            // Only when there is more than one — on a single item it would print the same
            // number twice with an "each" between them.
            if (units > 1)
                sb.Append(Dim(" " + string.Format(StoreText.PriceEach, Isk(MarketFmt.RoundToDisplay(item.SalePrice ?? 0)))));

            // An offer has nothing coming to say: what happens next is the seller's contract.
            if (!buying) sb.Append(Br).Append(Ind).Append(Dim(Expect(line)));
            sb.Append(Br);
        }

        sb.Append(Br).Append("<font size=\"14\"><b>").Append(string.Format(StoreText.OrderTotalLine, Isk(total)))
          .Append("</b></font>").Append(Br);

        if (buying)
        {
            // ⚠️ The whole of what the seller has to do, spelled out with the entity as a link
            // and the amount as the box in the game names it: a contract to anyone else, or
            // asking another sum, is one the order may never match.
            sb.Append(Br).Append(string.Format(StoreText.OfferMakeContract,
                                               Entity(store.BuyAssigneeId, store.BuyAssigneeType, store.BuyAssigneeName),
                                               Isk(total)))
              .Append(Br);
            if (BuyPlace(store) is { Length: > 0 } place)
                sb.Append(string.Format(StoreText.OfferContractAt, Esc(place))).Append(Br);
            sb.Append(Dim(string.Format(StoreText.OfferPutReference, reference))).Append(Br);
        }
        // Always stated, even when it is simply the sender. It is the one detail a buyer cannot
        // check afterwards, and someone who meant to name a third party and whose link did not
        // parse finds out here rather than when the contract lands on the wrong name.
        else if (toName.Length > 0)
            sb.Append(string.Format(StoreText.ContractMadeOutTo, Esc(toName))).Append(Br);

        sb.Append("<br>");

        // ⚠️ In red, because it is the one line in a confirmation that is bad news. Everything
        // around it says what WAS ordered, and a rejection set in the same grey as the rest is
        // read as part of the receipt — the buyer discovers what is missing when it does not
        // arrive.
        if (parsed.Unknown.Count > 0)
            sb.Append(Warn(string.Format(StoreText.NotOrdered, Esc(string.Join(", ", parsed.Unknown)))))
              .Append(Gap).Append(hint);

        // ⚠️ Said out loud. The order was reduced to fit what one mail may ask for, and a
        // quantity quietly changed between what somebody wrote and what they are charged for is
        // the sort of thing that is only ever discovered in an argument.
        if (parsed.Trimmed)
            sb.Append(Warn(string.Format(StoreText.OrderTrimmed, MaxLinesPerOrder, MaxUnitsPerLine)))
              .Append(Gap);

        sb.Append(Dim(StoreText.ReplyWithStatus));

        await ReplyAsync(store, log,
            string.Format(buying ? StoreText.SubjectOffer : StoreText.SubjectOrder, store.Name, reference),
            sb.ToString(), ct);
    }

    /// <summary>A character, corporation or alliance as a link the game opens, by id.</summary>
    private static string Entity(long id, string kind, string name)
    {
        // The type a showinfo link names an instance by: 1373 does for any character.
        var type = kind switch { "corporation" => 2, "alliance" => 16159, _ => 1373 };
        return $"<a href=\"showinfo:{type}//{id}\">{Esc(name)}</a>";
    }

    // ── STATUS ────────────────────────────────────────────────────────────────

    private async Task StatusAsync(AppDbContext db, Store store, StoreMail log, CancellationToken ct)
    {
        // ⚠️ A reference is accepted but not required. A buyer knows what they ordered, not what
        // this app called it, and asking them to dig a six-character code out of an old mail to
        // ask "where is my stuff" is the app's filing system leaking into the conversation.
        // Without one, they get everything of theirs that is still open.
        var orders = await FindOrderAsync(db, store, log, ct);

        if (orders.Count > 0)
            log.OrderRef = string.Join(", ", orders.Select(o => o.OrderRef)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(r => r, StringComparer.OrdinalIgnoreCase));
        else
        {
            // Everything still open for this sender. Matched on the buyer, so nobody can read
            // anyone else's orders by asking.
            orders = await db.TrackedOrders
                .Where(o => o.StoreId == store.Id && o.BuyerId == log.PartyId
                         && o.OrderRef != "" && o.Status == "pending")
                .ToListAsync(ct);
        }

        if (orders.Count == 0)
        {
            log.Outcome = "ok";
            log.Detail  = Owner(() => SalesText.MailStoreNothingOpen);
            await ReplyAsync(store, log, string.Format(StoreText.SubjectNoOpenOrders, store.Name),
                StoreText.NoOpenOrders + Gap + await UsageAsync(db, store, ct), ct);
            return;
        }

        var names = await TypeNamesAsync(db, store, orders.Select(o => o.TypeId).Distinct().ToList(), ct);

        var titled  = orders.Count > 0 && log.OrderRef.Length > 0
            ? string.Format(StoreText.OrderHeading, log.OrderRef)
            : StoreText.YourOpenOrders;

        var several = orders.Select(o => o.OrderRef).Distinct().Count() > 1;

        // One chunk per order, built whole so a split never lands inside one. Grouped by order
        // because that is the unit the buyer placed and the reference they quote back to cancel.
        var blocks = new List<string>();

        foreach (var group in orders.GroupBy(o => o.OrderRef).OrderBy(g => g.Key))
        {
            var lines = group.ToList();
            var block = new StringBuilder();

            if (several) block.Append("<b>").Append(group.Key).Append("</b>").Append(Br);

            foreach (var o in lines)
            {
                var unit = o.Units > 0 ? MarketFmt.RoundToDisplay(o.PurchasePrice / o.Units) : 0;

                // Same shape as the confirmation: total first, unit price after in brackets, so
                // the two mails read alike and the totals line up down the page.
                block.Append("<b>").Append(o.Units.ToString("N0")).Append(" × </b>")
                     .Append("<a href=\"showinfo:").Append(o.TypeId).Append("\">")
                     .Append(Esc(NameOf(names, o.TypeId))).Append("</a>")
                     .Append(" — <b>").Append(Isk(o.PurchasePrice)).Append("</b>");

                if (o.Units > 1) block.Append(Dim(" " + string.Format(StoreText.PriceEach, Isk(unit))));

                block.Append(Br).Append(Ind).Append(Dim(Describe(o, store))).Append(Br);
            }

            // Per order, not per line: every line of one order shares its buyer and its
            // destination, and repeating them under each item would be noise.
            // Sell lines only: an offer's contract is the seller's own, to the store.
            var contractTo = lines.Where(o => !o.IsBuy).Select(o => o.ContractToName)
                                  .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            if (contractTo is not null)
                block.Append(Ind).Append(Dim(string.Format(StoreText.ContractTo, Esc(contractTo)))).Append(Br);

            if (lines.Count > 1)
                block.Append(Ind).Append(Dim(string.Format(StoreText.OrderTotal, Isk(lines.Sum(o => o.PurchasePrice)))))
                     .Append(Br);

            block.Append(Br);
            blocks.Add(block.ToString());
        }

        await ReplyInPartsAsync(store, log, string.Format(StoreText.SubjectOrderStatus, store.Name), titled, blocks, ct,
                                StoreText.StatusOneOrderHint);
    }

    /// <summary>
    /// What happens next for one line of a new order, in the buyer's terms.
    ///
    /// <para>Three answers, and the difference between them is the whole value of replying at
    /// all: it is on the shelf and reserved for you; it is already being built and here is the
    /// date; nothing exists yet and you are in the queue. "We will get back to you" is what this
    /// exists to avoid.</para>
    ///
    /// <para>⚠️ Reads what OrderFulfilmentService decided rather than deciding again. That pass
    /// owns which order claims which stock — running the same reasoning here would be a second
    /// opinion, and the two would disagree the moment either changed.</para>
    /// </summary>
    private static string Expect(TrackedOrder? o)
    {
        if (o is not null && OrderContractLinks.AwaitsAcceptance(o))
            return StoreText.ExpectContractWaiting;

        // ⚠️ The date, wherever there is one. A stock order gets one from the store's own
        // setting and a job order from its job, and a confirmation that says "reserved for you"
        // without saying when answers half the question the buyer asked.
        var due = o?.EstimatedDate is { Length: > 0 } d ? d : null;

        return o?.FulfilmentSource switch
        {
            "stock" => due is null
                        ? StoreText.ExpectInStock
                        : string.Format(StoreText.ExpectInStockDue, due),

            "job"   => due is null
                        ? StoreText.ExpectInBuild
                        : string.Format(StoreText.ExpectInBuildDue, due),

            _       => due is null
                        ? StoreText.ExpectOutOfStock
                        : string.Format(StoreText.ExpectOutOfStockDue, due),
        };
    }

    /// <summary>What one line of an order is doing, in words a buyer can act on.</summary>
    private static string Describe(TrackedOrder o, Store store) => o.IsBuy ? DescribeOffer(o, store) : o.Status switch
    {
        "completed" => StoreText.StateDelivered,

        // ⚠️ Says which kind of cancelled. An order withdrawn by the buyer and one ended because
        // they declined the contract look identical in the row, and only one of them is news —
        // and one cancelled after part of it was delivered says what they did get.
        "canceled"  => o.UnitsDelivered > 0
                        ? Plurals.Format(StoreText.ResourceManager, nameof(StoreText.StateDeliveredRestCancelledOther),
                                         o.UnitsDelivered, o.Units)
                        : o.LinkedContractId is not null
                        ? StoreText.StateContractDeclined
                        : StoreText.StateCancelled,

        // ⚠️ Part delivered, or only part on a contract: each part said. "Waiting for you to
        // accept it" is untrue of the units already accepted, and "delivered" of the rest.
        _ when PartWay(o) => Parts(o),

        // A contract on the table outranks everything else that could be said. It is the only
        // state where the next move is theirs.
        _ when OrderContractLinks.AwaitsAcceptance(o)
                    => StoreText.StateContractWaiting,

        _ => o.FulfilmentSource switch
        {
            "stock" => o.EstimatedDate is { Length: > 0 } sd
                        ? string.Format(StoreText.StateReadyContractDue, sd)
                        : StoreText.StateReady,
            "job"   => o.EstimatedDate is { Length: > 0 } d
                        ? string.Format(StoreText.StateInProductionDue, d)
                        : StoreText.StateInProduction,
            _       => o.EstimatedDate is { Length: > 0 } e
                        ? string.Format(StoreText.StateExpected, e)
                        : StoreText.StateWaitingOnMaterials,
        },
    };

    /// <summary>
    /// What one line of an offer to sell is doing: waiting on the seller's contract, waiting on
    /// the store to accept it, or paid.
    /// </summary>
    private static string DescribeOffer(TrackedOrder o, Store store) => o.Status switch
    {
        "completed" => StoreText.OfferPaid,
        "canceled"  => o.UnitsDelivered > 0
                        ? Plurals.Format(StoreText.ResourceManager, nameof(StoreText.StateDeliveredRestCancelledOther),
                                         o.UnitsDelivered, o.Units)
                        : o.LinkedContractId is not null
                        ? StoreText.OfferContractDeclined
                        : StoreText.StateCancelled,
        _ when o.UnitsDelivered + o.UnitsContracted >= o.Units && o.UnitsContracted > 0
                    => o.AsksMore
                        ? string.Format(StoreText.OfferContractAsksMore, Isk(o.ContractedPrice), Isk(o.PurchasePrice))
                        : StoreText.OfferContractWaiting,
        _ when o.UnitsDelivered + o.UnitsContracted > 0
                    => Plurals.Format(StoreText.ResourceManager, nameof(StoreText.OfferPartContractedOther),
                                      o.UnitsDelivered + o.UnitsContracted, o.Units),
        _ => BuyPlace(store) is { Length: > 0 } place
                ? string.Format(StoreText.OfferAwaitingContractAt, Esc(store.BuyAssigneeName), Isk(o.PurchasePrice), Esc(place))
                : string.Format(StoreText.OfferAwaitingContract, Esc(store.BuyAssigneeName), Isk(o.PurchasePrice)),
    };

    /// <summary>
    /// An order part way there, a part at a time: "1 of 2 delivered; 1 in production, expected
    /// 2026-09-28". What is neither delivered nor on a contract is said from the shelf and the
    /// jobs held for it — the source names the contract whenever one is waiting, so it cannot.
    /// </summary>
    private static string Parts(TrackedOrder o)
    {
        var parts = new List<string>();
        if (o.UnitsDelivered  > 0)
            parts.Add(Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartDeliveredOther), o.UnitsDelivered, o.Units));
        if (o.UnitsContracted > 0)
            parts.Add(Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartOnContractOther), o.UnitsContracted));

        var rest = o.Units - o.UnitsDelivered - o.UnitsContracted;
        var due  = o.EstimatedDate is { Length: > 0 } d ? d : null;
        if (rest > 0)
            parts.Add(o.StockOnHand >= rest
                ? due is null
                    ? Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartReadyOther), rest)
                    : Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartReadyContractDueOther), rest, due)
                : o.UnitsInBuild > 0
                    ? due is null
                        ? Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartInProductionOther), rest)
                        : Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartInProductionDueOther), rest, due)
                    : due is null
                        ? Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartWaitingOnMaterialsOther), rest)
                        : Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PartExpectedOther), rest, due));

        return string.Join(StoreText.PartsSeparator, parts);
    }

    // ── CANCEL ────────────────────────────────────────────────────────────────

    private async Task CancelAsync(AppDbContext db, Store store, StoreMail log, CancellationToken ct)
    {
        var orders = await FindOrderAsync(db, store, log, ct);
        if (orders.Count == 0)
        {
            // ⚠️ Says which reference it looked for. "No order of that reference" without naming
            // it leaves the reader unable to tell a typo from a missing order from a bug — and
            // when the bug was ours, it left them nothing to report either.
            var tried = What(log.Subject, log.Body);

            log.Outcome = "rejected";
            log.Detail  = Owner(() => tried.Length > 0
                ? string.Format(SalesText.MailStoreNoMatch, tried)
                : SalesText.MailStoreNoReference);

            await ReplyAsync(store, log, string.Format(StoreText.SubjectOrderNotFound, store.Name),
                (tried.Length > 0
                    ? string.Format(StoreText.NoOrderMatches, Esc(tried))
                    : StoreText.NoReferenceFound) +
                Br + Dim(StoreText.ReferencesLookLike) + Gap +
                await UsageAsync(db, store, ct), ct);
            return;
        }

        // ⚠️ Every reference in the mail, not the first. Somebody cancelling two orders writes
        // two references in one message, and answering about one of them while leaving the other
        // open is worse than refusing outright — the reply reads like both were dealt with.
        var refs = orders.Select(o => o.OrderRef)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();

        log.OrderRef = string.Join(", ", refs);

        // ⚠️ Only what is still pending. A line already delivered is not cancellable by mail —
        // the goods have moved — and quietly marking it cancelled would erase the sale.
        var open = orders.Where(o => o.Status == "pending").ToList();
        var kept = orders.Count - open.Count;

        foreach (var o in open)
        {
            o.Status      = "canceled";
            o.CompletedOn = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd");

            // ⚠️ Marked as told, because this reply IS the telling. Without it the update sweep
            // finds the status changed a minute later and sends a second mail about the same
            // cancellation — one saying it happened, one saying what was in it, and the buyer
            // left to work out that they are the same event.
            o.NotifiedState = StateOf(o);
        }

        if (open.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        var names = await TypeNamesAsync(db, store, orders.Select(o => o.TypeId).Distinct().ToList(), ct);

        // One order or several — whether there is more than one, not a count to agree with.
        var one  = refs.Count == 1;
        var list = string.Join(", ", refs);

        var sb = new StringBuilder();
        sb.Append(Head(string.Format(one ? StoreText.OrderCancelled : StoreText.OrdersCancelled, list)));

        if (open.Count > 0)
        {
            // Says WHAT was cancelled, not just how many lines. A count is a receipt for the
            // app's benefit; the buyer wants to see the thing they will not be getting.
            foreach (var group in refs)
            {
                var lines = open.Where(o =>
                    string.Equals(o.OrderRef, group, StringComparison.OrdinalIgnoreCase)).ToList();
                if (lines.Count == 0) continue;

                // Grouped under its reference when there is more than one, because the buyer is
                // cancelling orders — plural — and a flat list of items loses which was which.
                if (refs.Count > 1) sb.Append(Dim(group)).Append(Br);

                foreach (var o in lines)
                    sb.Append("<b>").Append(o.Units.ToString("N0")).Append(" × </b>")
                      .Append("<a href=\"showinfo:").Append(o.TypeId).Append("\">")
                      .Append(Esc(NameOf(names, o.TypeId))).Append("</a>")
                      .Append(Dim($" — {Isk(o.PurchasePrice)}")).Append(Br);

                if (refs.Count > 1) sb.Append(Br);
            }
        }
        else
        {
            sb.Append(one ? StoreText.NothingOpenToCancelSingle : StoreText.NothingOpenToCancelSeveral);
        }

        if (kept > 0)
            sb.Append(Br).Append(Dim(
                Plurals.Format(StoreText.ResourceManager, nameof(StoreText.LinesLeftAsTheyAreOther), kept)));

        await ReplyAsync(store, log,
                         string.Format(one ? StoreText.SubjectOrderCancelled : StoreText.SubjectOrdersCancelled,
                                       store.Name, list),
                         sb.ToString(), ct);
    }

    // ── Shared ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The orders a mail is about: every reference it names, and only ones belonging to this sender.
    ///
    /// <para>⚠️ Matched on the buyer as well as the reference. References are short enough to
    /// guess, and without this a stranger could read or cancel somebody else's order.</para>
    /// </summary>
    private static async Task<List<TrackedOrder>> FindOrderAsync(
        AppDbContext db, Store store, StoreMail log, CancellationToken ct)
    {
        var candidates = References(log.Subject).Concat(References(log.Body))
                         .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (candidates.Count == 0) return [];

        // ⚠️ EVERY candidate is offered to the database, and the one that exists wins. Taking
        // only the first match found in the text is what broke CANCEL: "CANCEL" is six letters
        // and every one of them — C, A, N, E, L — is in the reference alphabet, so the command
        // word itself looked like a reference and the real one was never reached.
        //
        // Filtering out the known commands would fix that one case and leave the next: any
        // six-letter word drawn from this alphabet reads as a reference. Asking which of them is
        // real settles all of them at once, and costs one query either way.
        var hits = await db.TrackedOrders
            .Where(o => o.StoreId == store.Id
                     && o.BuyerId == log.PartyId
                     && candidates.Contains(o.OrderRef))
            .ToListAsync(ct);

        // ⚠️ Every match, across every reference named. One mail can be about two orders, and
        // the caller — not this lookup — decides whether that means answering about all of them
        // or about the first.
        return hits;
    }

    /// <summary>What the buyer wrote that could have been a reference, in the order it appeared.</summary>
    internal static string What(string? subject, string? body)
    {
        var all = References(subject).Concat(References(body))
                  .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Count == 0 ? "" : string.Join(", ", all);
    }

    /// <summary>
    /// The ceiling on a mail body, <b>in UTF-8 bytes</b>.
    ///
    /// <para><b>⚠️ 8,000, not the 10,000 the ESI schema advertises.</b> The schema is wrong and
    /// the endpoint says so itself: a refused send answers
    /// <c>{"error":"Maximum body length is 8000"}</c>. Taken from that error, not deduced.</para>
    ///
    /// <para>⚠️ Counted in bytes, because the error does not say which unit its 8,000 is in and
    /// bytes are safe under either reading. A body inside 8,000 bytes is inside 8,000 characters
    /// as well — never the reverse — and our messages are full of —, × and ·, each one character
    /// and two or three bytes. If EVE counts characters we are slightly conservative; if it
    /// counts bytes we are exact.</para>
    /// </summary>
    private const int MaxBodyBytes = 8_000;

    /// <summary>
    /// Held back from every body for what is added after the blocks are measured: the heading,
    /// the part marker, the closing line. Measure the blocks alone and a mail that just fits
    /// becomes one that just does not — and an over-long mail is refused whole, not trimmed.
    /// </summary>
    private const int HeadroomBytes = 200;

    /// <summary>What one mail can actually carry, wrapper and all.</summary>
    private const int UsableBodyBytes = MaxBodyBytes - HeadroomBytes;

    /// <summary>The body's size in the unit the limit is enforced in.</summary>
    private static int Weigh(string s) => Encoding.UTF8.GetByteCount(s);

    /// <summary>A subject that is a reply or a forward — "RE:" or "FW:", any case.</summary>
    public static bool IsConversation(string? subject)
    {
        var s = Fold(subject ?? "").TrimStart();
        return s.StartsWith("RE:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("FW:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a send was refused for length — which no retry can change.</summary>
    private static bool TooLong(string? error) =>
        error is not null && error.Contains("body length", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Cuts a body down to something EVE will accept, at a line end, saying that it did.
    ///
    /// <para>⚠️ Only ever reached when pagination could not help — a single line longer than a
    /// whole mail. Losing the tail of one answer beats losing all of it, which is what an
    /// over-long send actually costs: the mail is refused, not trimmed.</para>
    /// </summary>
    private static string Fit(string full)
    {
        if (Weigh(full) <= MaxBodyBytes) return full;

        var cut  = Gap + StoreText.MessageCut;
        var room = MaxBodyBytes - Weigh(cut);

        var kept = new StringBuilder();
        foreach (var line in full.Split("<br>", StringSplitOptions.None))
        {
            var piece = kept.Length > 0 ? "<br>" + line : line;
            if (Weigh(kept.ToString()) + Weigh(piece) > room) break;
            kept.Append(piece);
        }

        // A first line already over the limit leaves nothing to keep. Cut it by characters
        // instead — it is markup by then, so the note explains what the mess is.
        if (kept.Length == 0)
        {
            var chars = Math.Min(full.Length, room / 3);
            kept.Append(full[..Math.Max(0, chars)]);
        }

        return kept + cut;
    }

    /// <summary>How many parts one answer may run to.</summary>
    private const int MaxParts = 5;

    /// <summary>
    /// Sends a reply as however many mails it takes.
    ///
    /// <para><b>⚠️ Split, not truncated.</b> A buyer with enough open orders would push a status
    /// reply past EVE's 10,000-character body limit, and the whole mail would be refused — so the
    /// answer to "where are my orders" would be silence. A sale posting can be designed to fit
    /// because its author controls its length; this is a list of whatever somebody has ordered,
    /// and nobody controls that.</para>
    ///
    /// <para>Blocks are whole orders, so a split never lands inside one. A block that is over the
    /// limit on its own is broken at line ends rather than sent — an over-long mail is refused
    /// outright, which loses all of it rather than splitting it awkwardly.</para>
    ///
    /// <para>Bounded, because every part is a send against the same rate limit as everything
    /// else. What does not fit says so rather than vanishing.</para>
    /// </summary>
    /// <param name="whenCut">A line for the end of the last part when some did not fit: where
    /// the reader can go instead (a status answer: ask about one order by its reference).</param>
    private async Task ReplyInPartsAsync(
        Store store, StoreMail log, string subject, string heading,
        IReadOnlyList<string> blocks, CancellationToken ct, string? whenCut = null)
    {
        var parts = Paginate(store, heading, blocks);

        var dropped = 0;
        if (parts.Count > MaxParts)
        {
            dropped = parts.Count - MaxParts;
            parts   = parts.Take(MaxParts).ToList();
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var last = i == parts.Count - 1;

            // An empty heading means the blocks carry their own — a price list already opens with
            // the posting's own title, and a second one above it reads as a mistake. It still
            // needs saying which page this is, so that much is added and nothing more.
            var title = heading.Length == 0
                ? (parts.Count > 1 ? string.Format(StoreText.PageOf, i + 1, parts.Count) : "")
                : parts.Count > 1 ? string.Format(StoreText.HeadingPart, heading, i + 1, parts.Count) : heading;

            var tail  = last && dropped > 0
                ? Dim(Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PagesDidNotFitOther), dropped)
                      + (whenCut is null ? "" : Br + whenCut))
                : "";

            await ReplyAsync(store, log,
                parts.Count > 1 ? string.Format(StoreText.SubjectPart, subject, i + 1, parts.Count) : subject,
                (title.Length > 0 ? Head(title) : "") + parts[i] + tail, ct);
        }
    }

    /// <summary>
    /// Splits blocks into however many mail bodies they need.
    ///
    /// <para>⚠️ Room is reserved for what every message is wrapped in — the store's own header
    /// and footer — and for this part's heading, on top of the standing headroom.</para>
    ///
    /// <para>Shared with the store screen's size warning, so what it predicts and what actually
    /// gets sent cannot disagree.</para>
    /// </summary>
    private List<string> Paginate(Store store, string heading, IReadOnlyList<string> blocks)
    {
        var parts = new List<string>();
        var sb    = new StringBuilder();

        var room = UsableBodyBytes - Weigh(Wrap(store, "")) - Weigh(Head(heading)) - PartExtras(heading);
        if (room < 1_000) room = 1_000;

        foreach (var block in blocks.SelectMany(b => AtLineEnds(b, room)))
        {
            if (sb.Length > 0 && Weigh(sb.ToString()) + Weigh(block) > room)
            {
                parts.Add(sb.ToString());
                sb.Clear();
            }
            sb.Append(block);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        if (parts.Count == 0) parts.Add("");

        return parts;
    }

    /// <summary>A count of each plural form a language uses, to measure the longest note.</summary>
    private static readonly int[] PluralSamples = [1, 2, 5, 999];

    /// <summary>
    /// What a part adds after its blocks are measured that <see cref="HeadroomBytes"/> may not
    /// cover: its "(2 of 5)" marker and, on the last one, the note that pages were left out, in
    /// the words of the store's language. English needs about 140 of the 200 held back and
    /// reserves nothing more; Russian's two bytes a letter, or three in Chinese, Japanese and
    /// Korean, take the note past it, and a full last part would come out cut by
    /// <see cref="Fit"/> — so the difference is reserved here.
    /// </summary>
    private static int PartExtras(string heading)
    {
        var marker = heading.Length == 0
            ? Weigh(Head(string.Format(StoreText.PageOf, MaxParts, MaxParts)))
            : Weigh(Head(string.Format(StoreText.HeadingPart, heading, MaxParts, MaxParts)));
        var note = PluralSamples.Max(n =>
            Weigh(Dim(Plurals.Format(StoreText.ResourceManager, nameof(StoreText.PagesDidNotFitOther), n)
                      + Br + StoreText.StatusOneOrderHint)));
        return Math.Max(0, marker - Weigh(Head(heading)) + note - HeadroomBytes);
    }

    /// <summary>
    /// Breaks one over-long block at line ends so it can be sent at all.
    ///
    /// <para>⚠️ Only at <c>&lt;br&gt;</c>. Cutting at a byte offset lands inside a tag or an
    /// anchor as often as not, and half a <c>&lt;font color&gt;</c> colours the rest of the
    /// message. A block already inside the budget comes back untouched, which is every block in
    /// an ordinary reply.</para>
    /// </summary>
    private static IEnumerable<string> AtLineEnds(string block, int room)
    {
        if (Weigh(block) <= room) { yield return block; yield break; }

        var sb = new StringBuilder();
        foreach (var line in block.Split("<br>", StringSplitOptions.None))
        {
            var piece = sb.Length > 0 ? "<br>" + line : line;
            if (sb.Length > 0 && Weigh(sb.ToString()) + Weigh(piece) > room)
            {
                yield return sb.ToString();
                sb.Clear();
                piece = line;
            }
            sb.Append(piece);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private async Task ReplyAsync(Store store, StoreMail log, string subject, string body, CancellationToken ct)
    {
        // ⚠️ Last line of defence, after pagination has already sized the parts. A body with no
        // line ends to break at can still come out over — and EVE refuses an over-long mail
        // whole, so the buyer gets silence rather than a long answer. Cut, say so, and send.
        var full = Fit(Wrap(store, body));

        var (ok, error) = await mail.SendMailAsync(
            store.CharacterId, Trim(subject), full,
            [new EsiMailRecipientItem(log.PartyId, "character")], ct);

        if (!ok)
        {
            // ⚠️ "failed", not "error", when the mail can never be accepted. Only an error is
            // retried, and retrying a body EVE has already measured and refused spends three
            // more calls against the character's allowance to be told the same thing again.
            log.Outcome = TooLong(error) ? "failed" : "error";
            log.Detail  = Owner(() => string.Format(SalesText.MailStoreReplyFailed, error));
        }
        else if (log.Outcome.Length == 0) log.Outcome = "ok";

        // ⚠️ Recorded either way. A reply that failed is the one worth keeping: it holds the body
        // that was rejected and the length of it, which is most of what says why. Dropping it left
        // the inbound row saying "error" with nothing to inspect.
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.StoreMails.Add(new StoreMail
        {
            StoreId   = store.Id,
            Direction = "out",
            PartyId   = log.PartyId,
            PartyName = log.PartyName,
            Subject   = subject,
            Body      = full,
            Command   = log.Command,
            Outcome   = ok ? "ok" : TooLong(error) ? "failed" : "error",
            Detail    = Owner(() => ok
                ? (full.Length < Wrap(store, body).Length ? SalesText.MailStoreTrimmed : "")
                : string.Format(SalesText.MailStoreNotSent, error, full.Length, Weigh(full))),
            OrderRef  = log.OrderRef,
            At        = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Item names for a mail to a buyer: in the store's language, falling back to the
    /// English for a name the SDE gives only in English.</summary>
    private static async Task<Dictionary<int, string>> TypeNamesAsync(
        AppDbContext db, Store store, List<int> typeIds, CancellationToken ct)
    {
        var names = await db.SdeTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
        foreach (var (id, name) in await SdeNames.InLanguageAsync(db, store.Language, SdeNameKind.Type,
                     typeIds.Select(t => (long)t), ct))
            names[(int)id] = name;
        return names;
    }

    /// <summary>An item's name from <see cref="TypeNamesAsync"/>, or its type id for one the SDE
    /// does not have.</summary>
    private static string NameOf(Dictionary<int, string> names, int typeId) =>
        names.TryGetValue(typeId, out var name) ? name : string.Format(StoreText.TypeFallback, typeId);

    // ── Parsing ───────────────────────────────────────────────────────────────

    /// <summary>Leading Re:/Fwd: on a reply, in the forms EVE and its players produce.</summary>
    [GeneratedRegex(@"^\s*(re|fw|fwd)\s*:\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ReplyPrefix { get; }

    /// <summary>
    /// The command keyword, from the subject.
    ///
    /// <para>The subject rather than the body because a body is quoted, greeted and signed, and
    /// any of that can contain the word "order". A subject is short, deliberate, and survives a
    /// reply intact — which is what lets a buyer answer our own mail and be understood.</para>
    /// </summary>
    internal static string ParseCommand(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return "";

        var s = Fold(subject);
        // Repeatedly, because "Re: Fwd: Re: ORDER" is a real subject line.
        for (var i = 0; i < 5; i++)
        {
            var stripped = ReplyPrefix.Replace(s, "");
            if (stripped == s) break;
            s = stripped;
        }

        var word = s.Trim().Split([' ', '\t', ':', '-', ','], StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault()?.ToUpperInvariant() ?? "";

        return word is "PRICES" or "PRICE" or "LIST" ? "PRICES"
             : word is "ORDER" or "BUY"              ? "ORDER"
             // The other way round: an offer to sell to a store's Buy listing.
             : word is "SELL" or "OFFER"             ? "SELL"
             : word is "STATUS"                      ? "STATUS"
             : word is "CANCEL"                      ? "CANCEL"
             // ⚠️ INFO used to be a third spelling of HELP. It is its own command now, and the
             // handler falls back to the usage when a store has written no information — so a
             // buyer who mails INFO at a store that has nothing to say still gets an answer,
             // and the word keeps meaning what it did before anyone filled the box in.
             : word is "INFO" or "ABOUT"              ? "INFO"
             : word is "HELP" or "COMMANDS" or "USAGE" ? "HELP"
             : "";
    }

    /// <summary>
    /// ⚠️ Bounded by ASCII letters and digits, not <c>\b</c>: .NET counts kana and hanzi as word
    /// characters, and Chinese and Japanese write a reference straight against the words around
    /// it — 注文QABCDEを — where <c>\b</c> finds no edge and the reference goes unseen.
    /// </summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_])([ABCDEFGHJKLMNPQRTUVWXYZ2346789]{6})(?![A-Za-z0-9_])", RegexOptions.Compiled)]
    private static partial Regex RefPattern { get; }

    /// <summary>
    /// Everything in the text shaped like an order reference.
    ///
    /// <para>⚠️ All of them, not the first. The alphabet excludes the characters that misread
    /// when typed back — no O against 0, no I or 1, no S against 5 — but plenty of ordinary
    /// words survive it, "CANCEL" among them. Which of these is a real order is a question for
    /// the database, not for a regex.</para>
    /// </summary>
    internal static IEnumerable<string> References(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : RefPattern.Matches(Fold(Strip(text))).Select(m => m.Groups[1].Value);

    /// <summary>
    /// A buyer's text as the parser reads it: full-width letters, digits, brackets and spaces as
    /// their ordinary forms (Unicode NFKC). A Chinese, Japanese or Korean keyboard types ＳＴＡＴＵＳ,
    /// ５ and a full-width space as readily as the ASCII ones, and means the same.
    /// </summary>
    internal static string Fold(string s) => s.Normalize(NormalizationForm.FormKC);

    /// <summary>Adds each name folded the way <see cref="Fold"/> folds a buyer's line, so a name
    /// written with full-width characters in the catalogue is still found in a folded line.</summary>
    internal static void AddFoldedNames(Dictionary<string, PostingItemView> byName)
    {
        foreach (var (name, item) in byName.ToList())
            byName.TryAdd(Fold(name), item);
    }

    // Codes come from OrderReference, shared with orders entered by hand — they draw from one
    // pool because a buyer quoting a code is answered by a lookup that knows nothing about which
    // shop, or whether a shop was involved at all.
    /// <summary>
    /// A link the buyer dragged into the mail.
    ///
    /// <para>EVE writes these as <c>showinfo:&lt;typeId&gt;</c> for a thing, and
    /// <c>showinfo:&lt;typeId&gt;//&lt;entityId&gt;</c> for a particular one of something — a
    /// character, a corporation, an alliance. The presence of the second number is what tells
    /// the two apart.</para>
    /// </summary>
    internal sealed record Dragged(int TypeId, long EntityId, string Text)
    {
        public bool IsItem => EntityId == 0;

        /// <summary>
        /// Which kind of entity, from the type it is an instance of — or "" for a kind that
        /// cannot be contracted to.
        ///
        /// <para>⚠️ A whitelist, not a fallback. This used to read every unrecognised instance
        /// link as a character, which is fine until somebody drags a STRUCTURE into an order —
        /// and people do, to say where they want it delivered. That would have made the contract
        /// out to a "character" whose id is a Keepstar.</para>
        ///
        /// <para>Characters carry their bloodline's type rather than one shared id, which is why
        /// this is a range and not a single number.</para>
        /// </summary>
        public string EntityKind => TypeId switch
        {
            2                              => "corporation",
            16159                          => "alliance",
            >= 1373 and <= 1386 or 34574   => "character",
            _                              => "",
        };

        /// <summary>Something a contract could actually be made out to.</summary>
        public bool IsContractable => !IsItem && EntityKind.Length > 0;
    }

    [GeneratedRegex(
        """<a\s+href\s*=\s*"?showinfo:(\d+)(?://(\d+))?"?[^>]*>(.*?)</a>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex ShowInfo { get; }

    /// <summary>A count: plain digits, or thousands grouped the way the buyer's client writes them —
    /// "1,000", "1.000", "1 000" with a space or the no-break space French and Russian use, "1'000".
    /// ⚠️ Only in threes, so "2.5" is never read as 25.</summary>
    private const string Count = @"(\d{1,3}(?:[,.'’   ]\d{3})+|\d+)";

    /// <summary>
    /// A counter word after the count, as buyers write one in their own language: 5個, 5个, 5개,
    /// 5隻 / 5艘 / 5척 for ships, 5台, 5件, 5 шт., 5 pcs, 5 units. ⚠️ Without it a count beside a
    /// dragged-in item matched nothing and the line was ordered as ONE — no error, the wrong
    /// quantity.
    /// </summary>
    private const string Counter = @"(?:\s*(?:個|个|隻|只|艘|機|台|件|点|개|척|대|шт\.?|штук[аи]?|pcs?\.?|units?))?";

    /// <summary>Quantity forms — the count always after the item, never before it. A name in
    /// Chinese, Japanese, Korean or Cyrillic may run straight into its count (リフター5個), as
    /// those languages write it; a Latin one needs the space, so "Archon2" is not split.</summary>
    [GeneratedRegex($@"^\s*(.+?)\s*[x*×]\s*{Count}{Counter}\s*$",   RegexOptions.Compiled)]
    private static partial Regex QtyTrailing { get; }
    [GeneratedRegex($@"^\s*(.+?)(?:\s+|(?<=[^\x00-\x7F])){Count}{Counter}\s*$", RegexOptions.Compiled)]
    private static partial Regex QtyBare { get; }

    /// <summary>Just a count, with or without an x — what is left beside a dragged item link.</summary>
    [GeneratedRegex($@"^\s*[x*×]?\s*{Count}{Counter}\s*[x*×]?\s*$", RegexOptions.Compiled)]
    private static partial Regex CountOnly { get; }

    /// <summary>What one mail asked to buy.</summary>
    internal sealed record ParsedOrder(
        List<(PostingItemView Item, long Units)> Lines,
        List<string> Unknown,
        Dragged? ContractTo,
        /// <summary>A quantity was reduced or a line dropped to keep the order within bounds.</summary>
        bool Trimmed = false);

    /// <summary>
    /// The most of one item a mailed order may ask for.
    ///
    /// <para><b>⚠️ This is a bound on untrusted input, not a business rule.</b> The quantity comes
    /// out of a mail anyone can send, and <c>TrackedOrder.Units</c> is an <c>int</c>: without a
    /// ceiling, "Archon x2147483648" cast to a NEGATIVE unit count — silently, because C# casts
    /// are unchecked — and that number then flowed into the order, the profit sums and the
    /// worklist's demand. Nothing about the mail looked wrong afterwards.</para>
    ///
    /// <para>A full stack: the most of one item the game holds in one place, and the most an
    /// item exchange contract can carry. It was 10,000, which kept arithmetic honest but turned
    /// away an offer of ore, ice or minerals sold by the hundred thousand. Anything above a stack
    /// cannot be delivered in one contract anyway. Totals over several orders are summed as
    /// <c>long</c>, so a few stack-sized lines do not wrap either.</para>
    /// </summary>
    internal const int MaxUnitsPerLine = int.MaxValue;

    /// <summary>
    /// The most lines one mailed order may create.
    ///
    /// <para>⚠️ One mail is one order, and every line is a row. Without this, a body full of item
    /// links is a few hundred rows in the Order Tracker from a single message.</para>
    /// </summary>
    internal const int MaxLinesPerOrder = 40;

    /// <summary>
    /// The most of a body this will read.
    ///
    /// <para>⚠️ The regexes here run over whatever arrives. EVE caps a body at 8,000, but that is
    /// EVE's rule and not ours to rely on — this is the one place in the app where a stranger
    /// chooses the input, so the input gets a length of our own choosing.</para>
    /// </summary>
    private const int MaxParseChars = 20_000;

    /// <summary>
    /// Reads the body into order lines.
    ///
    /// <para><b>Links first, names second.</b> Dragging an item out of the price list, the market
    /// or a hangar is one gesture and carries the type id, so there is nothing to spell and
    /// nothing to match — the buyer cannot get it wrong and neither can this. Typed names still
    /// work, because someone will always type.</para>
    ///
    /// <para>⚠️ Parsed from the HTML rather than from stripped text. The anchor IS the item; a
    /// strip that turned it into its own label would throw away the one unambiguous thing in the
    /// message and leave a name to guess at.</para>
    ///
    /// <para>Quantities follow the item — <c>Archon x2</c>, <c>Archon 2</c>, <c>x2</c> beside a
    /// dragged link, or nothing at all meaning one. Never before it: see ByName. The forms are
    /// tried against the catalogue rather than assumed, because an item name can legitimately end
    /// in a number and "Archon 2" would otherwise become an item called "Archon" only by luck.</para>
    ///
    /// <para>An entity link anywhere in the body — a character, a corporation — is read as who
    /// the contract should be made out to. Anywhere, because it is unambiguous wherever it sits:
    /// the link says what it is.</para>
    /// </summary>
    internal static ParsedOrder ParseOrder(
        string? body, IReadOnlyDictionary<string, PostingItemView> byName,
        IReadOnlyDictionary<int, PostingItemView> byTypeId)
    {
        var lines   = new List<(PostingItemView, long)>();
        var unknown = new List<string>();
        Dragged? contractTo = null;

        if (string.IsNullOrWhiteSpace(body)) return new ParsedOrder(lines, unknown, null);
        if (body.Length > MaxParseChars) body = body[..MaxParseChars];

        foreach (var raw in Lines(body))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            // A quoted reply carries our own mail back, links and all. Skipping these stops the
            // confirmation we just sent from being read as a second order for the same things.
            if (line.StartsWith('>')) continue;

            var links = ShowInfo.Matches(line)
                .Select(m => new Dragged(
                    int.TryParse(m.Groups[1].Value, out var t) ? t : 0,
                    m.Groups[2].Success && long.TryParse(m.Groups[2].Value, out var e) ? e : 0,
                    Tags.Replace(m.Groups[3].Value, "").Trim()))
                .ToList();

            // A structure, a station or a ship dragged in is not a mistake — people paste them to
            // say where they want things — it simply is not somebody a contract can be made out
            // to, so it is passed over rather than misread.
            contractTo ??= links.FirstOrDefault(l => l.IsContractable);

            // The line with its links taken out, which is where any count is — folded, so a
            // full-width ５ counts and a full-width name meets the folded catalogue.
            var rest = Fold(Decode(Tags.Replace(ShowInfo.Replace(line, " "), ""))).Trim();

            var items = links.Where(l => l.IsItem).ToList();
            if (items.Count > 0)
            {
                // A count beside the link applies to it. Several links on one line each mean one,
                // since a single number could not say which of them it belonged to.
                var units = items.Count == 1 && CountOnly.Match(rest) is { Success: true } c
                    ? Qty(c.Groups[1].Value)
                    : 1;

                foreach (var link in items)
                {
                    if (byTypeId.TryGetValue(link.TypeId, out var known))
                        lines.Add((known, Math.Max(1, units)));
                    else
                        unknown.Add(link.Text.Length > 0 ? link.Text : string.Format(StoreText.UnknownLink, link.TypeId));
                }
                continue;
            }

            if (rest.Length == 0) continue;

            // No link: read it as text, trying each shape against the catalogue rather than
            // picking one and hoping.
            var parsed = ByName(rest, byName);
            if (parsed is { } hit) lines.Add(hit);
            else if (!IsChatter(rest)) unknown.Add(rest);
        }

        // The same item twice on one order is one line for that many.
        var merged = lines.GroupBy(l => l.Item1.TypeId)
                          .Select(g => (g.First().Item1, Units: g.Sum(x => x.Item2)))
                          .ToList();

        // ⚠️ Bounded AFTER merging, because the merge is where the number gets big: five lines of
        // a billion each pass any per-line check and sum to five billion.
        var trimmed = merged.Count > MaxLinesPerOrder
                   || merged.Any(l => l.Units > MaxUnitsPerLine);

        return new ParsedOrder(
            merged.Take(MaxLinesPerOrder)
                  .Select(l => (l.Item1, Math.Clamp(l.Units, 1, MaxUnitsPerLine)))
                  .ToList(),
            unknown.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            contractTo,
            trimmed);
    }

    /// <summary>
    /// A typed line as an item and a count, or null when nothing in the catalogue fits.
    ///
    /// <para>⚠️ Every shape is tested against the catalogue and the first that MATCHES wins —
    /// not the first that parses. "Archon 2" splits happily into "Archon" and 2, but so would an
    /// item genuinely called something ending in a number, and only the catalogue knows which is
    /// which.</para>
    /// </summary>
    private static (PostingItemView, long)? ByName(
        string text, IReadOnlyDictionary<string, PostingItemView> byName)
    {
        // Whole line first: an item whose name ends in a number is still just its name.
        if (byName.TryGetValue(Clean(text), out var whole)) return (whole, 1);

        // ⚠️ The count always FOLLOWS the item. "2 x Archon" used to be accepted too, and the
        // trouble is what happens when somebody puts two items on one line: in "Archon 2 Chimera"
        // the 2 could belong to either, and no rule can tell which was meant. Accepting only one
        // side removes the question — the number attaches to the thing before it, always — and a
        // line written the other way round is reported as unrecognised rather than guessed at.
        foreach (var (pattern, nameGroup, qtyGroup) in new[]
                 {
                     (QtyTrailing, 1, 2),   // Archon x2, Archon x 2
                     (QtyBare,     1, 2),   // Archon 2
                 })
        {
            if (pattern.Match(text) is not { Success: true } m) continue;

            var name  = Clean(m.Groups[nameGroup].Value);
            var units = Qty(m.Groups[qtyGroup].Value);
            if (units > 0 && byName.TryGetValue(name, out var item)) return (item, units);
        }

        return null;
    }

    private static string Clean(string s) => s.Trim().Trim('-', ':', '.', ',', ';').Trim();

    // The digits of a Count: its separators are only ever grouping.
    private static long Qty(string s) =>
        long.TryParse(string.Concat(s.Where(char.IsAsciiDigit)), System.Globalization.NumberStyles.None,
                      System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>
    /// Greetings, sign-offs and thanks — the human parts of a mail, which are not failed order
    /// lines and should not be reported back as things we could not find.
    /// </summary>
    private static bool IsChatter(string line)
    {
        var l = line.Trim().TrimEnd('!', '.', '?');
        if (l.Length <= 2) return true;
        return l.StartsWith("thank",   StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("hi",      StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("hello",   StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("please",  StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("cheers",  StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("o7",      StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("regards", StringComparison.OrdinalIgnoreCase);
    }

    // ── Text ──────────────────────────────────────────────────────────────────

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex Tags { get; }
    [GeneratedRegex(@"<br\s*/?>|</p\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex Breaks { get; }

    /// <summary>The body split into lines, with the markup left in place.</summary>
    private static IEnumerable<string> Lines(string html) =>
        Breaks.Replace(html, "\n").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static string Decode(string s) => System.Net.WebUtility.HtmlDecode(s);

    [GeneratedRegex(@"<a\b[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Anchor { get; }

    /// <summary>
    /// A mail body as plain text, for the record rather than for parsing. EVE bodies are HTML —
    /// line breaks are &lt;br&gt; and anything dragged in arrives as an anchor — so a naive split
    /// on newlines finds one enormous line.
    /// </summary>
    internal static string Strip(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var s = Breaks.Replace(html, "\n");
        // The anchor's TEXT is the name a person would read.
        s = Anchor.Replace(s, "$1");
        s = Tags.Replace(s, "");
        return Decode(s).Replace("\r\n", "\n").Replace('\r', '\n');
    }
    /// <summary>
    /// A name made safe to drop into a mail body.
    ///
    /// <para>⚠️ Angle brackets removed rather than entity-encoded, and nothing else touched.
    /// EVE's mail renderer does not decode HTML entities — it draws them — so HtmlEncode turned
    /// an ampersand in a corporation name into a literal "&amp;amp;" in front of the buyer, and
    /// the same mistake made the usage text's indentation appear as "&amp;nbsp;". The only
    /// characters that must not survive are the two that would be read as markup, and EVE type
    /// names contain neither.</para>
    /// </summary>
    private static string Esc(string s) => s.Replace("<", "").Replace(">", "");

    /// <summary>
    /// An indent.
    ///
    /// <para>⚠️ Literal spaces, and no entities. EVE's mail renderer does not decode
    /// entities — it draws them — so <c>&amp;nbsp;</c> and <c>&amp;#160;</c> both appeared
    /// verbatim in front of buyers.</para>
    ///
    /// <para>Plain spaces are enough: EVE does NOT collapse whitespace the way a browser
    /// does, measured by putting indented lines in a posting and reading the result.</para>
    /// </summary>
    private const string Ind = "   ";

    private static string Link(PostingItemView item) =>
        $"<a href=\"showinfo:{item.TypeId}\">{Esc(item.NameOverride is { Length: > 0 } n ? n : item.Shown)}</a>";

    /// <summary>⚠️ Whole ISK, because every figure reaching a mail has been through
    /// <see cref="MarketFmt.RoundToDisplay"/> — at billions the decimals are always ".00", and
    /// printing them suggests a precision the price does not have.</summary>
    private static string Isk(double v) => string.Format(StoreText.IskAmount, v);

    /// <summary>
    /// The store's own header and footer around a message body.
    ///
    /// <para>⚠️ Applied at the point of sending, so EVERY mail carries it — the answers, the
    /// rejections and the unprompted order updates alike. Adding it where each message is built
    /// would mean remembering it in six places, and the one forgotten would be the one somebody
    /// noticed.</para>
    ///
    /// <para>The text goes in exactly as written. It is the shop owner's, not a buyer's, so
    /// their markup is theirs to use.</para>
    /// </summary>
    private static string Wrap(Store store, string body)
    {
        // ⚠️ Through the EVE Mail output format, the same one a posting's static blocks use.
        // That is what turns [color=#rrggbb]…[/color] into a font tag and a typed newline into
        // <br>. Without it the markup that works in a posting arrived here as literal text, and
        // a multi-line footer came out as one long line — the same box, the same syntax, two
        // different behaviours depending on which screen it was typed into.
        var fmt  = OutputFormat.ByName("EVE Mail");
        var head = Mark(fmt, store.MessageHeader);
        var foot = Mark(fmt, store.MessageFooter);

        var sb = new StringBuilder();
        if (head.Length > 0) sb.Append(Tint(store.MessageHeaderColor, head)).Append(Gap);
        sb.Append(body);
        if (foot.Length > 0) sb.Append(Gap).Append(Tint(store.MessageFooterColor, foot));
        return sb.ToString();
    }

    /// <summary>
    /// Text in a colour, given the six-digit hex the pickers produce.
    ///
    /// <para>⚠️ EVE's colours are ARGB and the alpha is not optional — a six-digit value is read
    /// with a zero alpha, which is invisible text. The same widening the posting renderer does.</para>
    /// </summary>
    /// <summary>Free text as EVE mail: colour markup resolved, newlines turned into breaks.</summary>
    private static string Mark(OutputFormat fmt, string? text)
    {
        var s = (text ?? "").Trim();
        return s.Length == 0 ? "" : fmt.Finalize(s);
    }

    private static string Tint(string? hex, string text)
    {
        var rgb = (hex ?? "").Trim().TrimStart('#');
        if (rgb.Length == 6) rgb = "ff" + rgb;
        return rgb.Length == 8 ? $"<font color=\"#{rgb}\">{text}</font>" : text;
    }

    /// <summary>EVE rejects an over-long subject outright, which would lose the whole reply.</summary>
    private static string Trim(string subject) =>
        subject.Length <= 100 ? subject : subject[..100];
}

/// <summary>
/// The size of a store's rendered price list against the limit one mail can carry.
///
/// <para>⚠️ <see cref="Bytes"/> and <see cref="Limit"/> are UTF-8 bytes, not characters — see
/// the limit's own note. A posting of plain ASCII weighs what it looks like; one full of ×, —
/// and · weighs more than its character count suggests, which is exactly the case where a
/// posting that looks well inside the limit is not.</para>
/// </summary>
/// <param name="Bytes">The heaviest listing's mail.</param>
/// <param name="Parts">Mails in all, every listing's together.</param>
/// <param name="Listings">Listings that render: each is a mail of its own whatever its size.</param>
public record PriceListSize(int Bytes, int Limit, int Parts, int Listings = 1)
{
    /// <summary>True when a listing would arrive as more than one mail.</summary>
    public bool Splits => Parts > Listings;

    /// <summary>How far past the limit, or zero when it fits.</summary>
    public int Over => Math.Max(0, Bytes - Limit);
}
