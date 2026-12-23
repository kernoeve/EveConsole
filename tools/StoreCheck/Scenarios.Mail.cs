using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The store's mail: buyers' mails delivered to Pilot Alpha through the made-up ESI, read by the
//  app's own mail fetch, answered by the store's pass. What came back is read off the made-up
//  ESI's sent list, what was booked off the order table, and the store's own log.
//  Then the EVE Mail screen: compose, reply and forward, sent through the same ESI.
// ─────────────────────────────────────────────────────────────────────────────

sealed partial class Scenarios
{
    private readonly EveMailService _mail = Ui.Services.GetRequiredService<EveMailService>();

    private const string StoreName = "Made-Up Emporium";

    /// <summary>A buyer's mail to the store's character. Its id.</summary>
    private int MailIn(long from, string subject, string body = "") =>
        world.Deliver(from, subject, body.Length > 0 ? body : " ", [new MailRecipient(FakeWorld.AlphaId, "character")]);

    /// <summary>Alpha's mailbox read as the poll reads it, then one pass of the store.</summary>
    private async Task PassAsync()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var r = await _mail.FetchHeadersAsync(FakeWorld.AlphaId, db, CancellationToken.None);
            Check.That(r.Success, $"reading Pilot Alpha's mail failed: {r.ErrorMessage}");
        }
        await _storeMail.RunOnceAsync();
    }

    /// <summary>What the store sent to someone since a point on the sent list.</summary>
    private List<SentMail> RepliesTo(long who, int since)
    {
        lock (world.SentMail)
            return world.SentMail.Skip(since).Where(m => m.From == FakeWorld.AlphaId && m.Recipients.Any(r => r.RecipientId == who)).ToList();
    }

    private int SentCount { get { lock (world.SentMail) return world.SentMail.Count; } }

    private async Task<StoreMail?> LogOfAsync(int mailId)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.StoreMails.AsNoTracking().FirstOrDefaultAsync(m => m.StoreId == _storeId && m.Direction == "in" && m.MailId == mailId);
    }

    private async Task MailAsync()
    {
        // The web part left updates owed to its buyers (they asked for mail on the site): the
        // first pass mails them, before anyone has written in.
        var since = SentCount;
        await PassAsync();
        var updates = RepliesTo(FakeWorld.BravoId, since).Count;
        await PassAsync();
        Check.Equal(0, RepliesTo(FakeWorld.BravoId, since).Count - updates, "updates sent again on a pass with nothing new");

        // ── A round of buyers' mails ─────────────────────────────────────────
        since = SentCount;
        var prices   = MailIn(FakeWorld.BravoId, "PRICES");
        var order    = MailIn(FakeWorld.BravoId, "Order", $"Testhull x1<br><a href=\"showinfo:{FakeWorld.Part}\">Test Component</a> 3<br>");
        var help     = MailIn(FakeWorld.BravoId, "help");
        var info     = MailIn(FakeWorld.BravoId, "INFO");
        var hello    = MailIn(FakeWorld.CharlieId, "Hello there", "Just saying hello.");
        var hiAgain  = MailIn(FakeWorld.BravoId, "Hello again", "Still here.");
        var reply    = MailIn(FakeWorld.BravoId, "Re: your order", "Thanks!");
        var nonsense = MailIn(FakeWorld.BravoId, "ORDER", "Imaginary Widget 2");
        var noRef    = MailIn(FakeWorld.BravoId, "CANCEL ZZZZZZ");
        var stranger = MailIn(FakeWorld.ZuluId, "PRICES");
        var charlie  = MailIn(FakeWorld.CharlieId, "STATUS");
        var offer    = MailIn(FakeWorld.CharlieId, "SELL", "Mineral Alpha 500");
        await PassAsync();
        await PassAsync();   // ten a pass at most

        async Task Logged(int mailId, string command, string outcome, string what)
        {
            var log = await LogOfAsync(mailId);
            Check.That(log is not null, $"{what}: nothing in the store's log");
            if (log is null) return;
            Check.Equal(command, log.Command, $"{what}: the command read");
            Check.Equal(outcome, log.Outcome, $"{what}: the outcome");
        }
        await Logged(prices, "PRICES", "ok", "PRICES");
        await Logged(order, "ORDER", "ok", "an order for a hull and three parts");
        await Logged(help, "HELP", "ok", "HELP");
        await Logged(info, "INFO", "ok", "INFO");
        await Logged(hello, "HELP", "ok", "a mail with no keyword");
        await Logged(hiAgain, "", "unknown", "a mail with no keyword from somebody just sent the usage");
        Check.Equal(SalesText.MailStoreNoKeywordAlreadyTold, (await LogOfAsync(hiAgain))?.Detail, "why the second mail with no keyword was left");
        await Logged(reply, "", "ignored", "a reply");
        await Logged(nonsense, "ORDER", "rejected", "an order for nothing on the list");
        await Logged(noRef, "CANCEL", "rejected", "CANCEL with a reference nobody has");
        await Logged(stranger, "PRICES", "rejected", "a mail from somebody not on the list");
        await Logged(charlie, "STATUS", "ok", "STATUS from a pilot allowed through the alliance");
        await Logged(offer, "SELL", "ok", "an offer to sell 500 of the mineral");
        Check.Equal(SalesText.MailStoreNotOnList, (await LogOfAsync(stranger))?.Detail, "why the stranger was not answered");
        Check.Equal(SalesText.MailStoreConversation, (await LogOfAsync(reply))?.Detail, "why the reply was left alone");

        var toBravo = RepliesTo(FakeWorld.BravoId, since);
        bool Got(string subject) => toBravo.Any(m => m.Subject == subject);
        Check.That(toBravo.Any(m => m.Subject.StartsWith(StoreName, StringComparison.Ordinal) && m.Body.Contains("Testhull", StringComparison.Ordinal)
                                    && !m.Subject.Contains(" #", StringComparison.Ordinal)),
            $"no price list naming the hull went to Pilot Bravo: {string.Join(" | ", toBravo.Select(m => m.Subject))}");
        Check.That(Got(string.Format(StoreText.HowToOrder, StoreName)), "no usage went to Pilot Bravo");
        Check.That(Got(string.Format(StoreText.SubjectAbout, StoreName)), "no INFO answer went to Pilot Bravo");
        Check.That(toBravo.Any(m => m.Body.Contains("Open every made-up day.", StringComparison.Ordinal)), "the INFO answer is not the store's own words");
        Check.That(Got(string.Format(StoreText.SubjectOrderNotUnderstood, StoreName)), "no answer to the order for nothing on the list");
        Check.That(toBravo.Any(m => m.Body.Contains("Imaginary Widget", StringComparison.Ordinal)), "the answer does not name what was not found");
        Check.That(Got(string.Format(StoreText.SubjectOrderNotFound, StoreName)), "no answer to CANCEL with a reference nobody has");
        Check.Equal(0, toBravo.Count(m => m.Subject.Contains("Re: your order", StringComparison.Ordinal)), "answers to a reply");
        Check.Equal(0, RepliesTo(FakeWorld.ZuluId, since).Count, "answers to somebody not on the list");
        Check.Equal(0, toBravo.Count(m => m.Body.Contains(StoreText.NotRecognised[..20], StringComparison.Ordinal)), "usage sent again to a buyer just sent it");

        // The order: booked as two lines under one reference, and the buyer told it.
        var orderLog = await LogOfAsync(order);
        var booked = (await OrdersAsync()).Where(o => o.OrderRef == orderLog?.OrderRef && o.OrderRef.Length > 0).ToList();
        Check.That(booked.Any(o => o.TypeId == FakeWorld.Hull && o.Units == 1) && booked.Any(o => o.TypeId == FakeWorld.Part && o.Units == 3)
                   && booked.All(o => o.BuyerId == FakeWorld.BravoId && o.Status == "pending" && o.ContractToId == FakeWorld.BravoId),
            $"the mail order booked: {string.Join("; ", booked.Select(Describe))}");
        var placed = toBravo.FirstOrDefault(m => m.Subject == string.Format(StoreText.SubjectOrder, StoreName, orderLog?.OrderRef));
        Check.That(placed is not null && placed.Body.Contains("Testhull", StringComparison.Ordinal), "the order's confirmation did not go, or does not name the hull");

        var toCharlie = RepliesTo(FakeWorld.CharlieId, since);
        Check.Equal(1, toCharlie.Count(m => m.Subject == string.Format(StoreText.HowToOrder, StoreName) && m.Body.Contains(StoreText.NotRecognised[..20], StringComparison.Ordinal)),
            "usage sent for a mail with no keyword");
        var offerLog = await LogOfAsync(offer);
        Check.That(toCharlie.Any(m => m.Subject == string.Format(StoreText.SubjectOffer, StoreName, offerLog?.OrderRef)), $"no offer confirmation went to Pilot Charlie: {string.Join(" | ", toCharlie.Select(m => m.Subject))}");
        var offered = (await OrdersAsync()).FirstOrDefault(o => o.OrderRef == offerLog?.OrderRef);
        Check.That(offered is { Side: StorePosting.Buy, Units: 500, TypeId: FakeWorld.MinA }, $"the offer booked: {Describe(offered)}");
        Check.That(toCharlie.Any(m => m.Subject == string.Format(StoreText.SubjectOrderStatus, StoreName)), "no status answer went to Pilot Charlie");

        // Handled mail is marked read in the mailbox.
        lock (world.Alpha.Mail)
            Check.That(world.Alpha.Mail.Where(m => m.MailId == prices || m.MailId == order || m.MailId == stranger).All(m => m.IsRead),
                "a handled mail is still unread in Pilot Alpha's mailbox");

        // ── STATUS and CANCEL by reference ───────────────────────────────────
        since = SentCount;
        var reference = orderLog?.OrderRef ?? "";
        var status = MailIn(FakeWorld.BravoId, "STATUS " + reference);
        await PassAsync();
        Check.Equal(reference, (await LogOfAsync(status))?.OrderRef, "the reference STATUS was asked about");
        Check.That(RepliesTo(FakeWorld.BravoId, since).Any(m => m.Subject == string.Format(StoreText.SubjectOrderStatus, StoreName)
                                                             && m.Body.Contains(string.Format(StoreText.OrderHeading, reference), StringComparison.Ordinal)),
            "the status answer does not head the order by its reference");

        // An update the store owes: the hull comes off the shelf.
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var hull = await db.TrackedOrders.FirstAsync(o => o.OrderRef == reference && o.TypeId == FakeWorld.Hull);
            hull.FulfilmentSource = "stock";
            await db.SaveChangesAsync();
        }
        since = SentCount;
        await PassAsync();
        var update = RepliesTo(FakeWorld.BravoId, since).FirstOrDefault(m => m.Subject == string.Format(StoreText.SubjectOrder, StoreName, reference));
        Check.That(update is not null && update.Body.Contains(string.Format(StoreText.UpdateHeading, reference), StringComparison.Ordinal),
            "no update about the hull coming off the shelf");

        since = SentCount;
        var cancel = MailIn(FakeWorld.BravoId, "CANCEL", "Please cancel " + reference);
        await PassAsync();
        Check.Equal("ok", (await LogOfAsync(cancel))?.Outcome, "CANCEL by reference");
        Check.That((await OrdersAsync()).Where(o => o.OrderRef == reference).All(o => o.Status == "canceled"), "the order is still open after CANCEL");
        Check.That(RepliesTo(FakeWorld.BravoId, since).Any(m => m.Subject.Contains(reference, StringComparison.Ordinal)), "no word that the order was cancelled");
        since = SentCount;
        await PassAsync();
        Check.Equal(0, RepliesTo(FakeWorld.BravoId, since).Count, "mails about an order the buyer cancelled themselves");

        // ── The purchase limit, and offers with nobody to contract to ─────────
        await UpdateStoreAsync(s => { s.LimitEnabled = true; s.LimitUnits = 3; s.LimitScope = "type"; s.LimitPeriod = "all"; });
        since = SentCount;
        var overLimit = MailIn(FakeWorld.BravoId, "ORDER", "Test Component x4");
        var limited   = MailIn(FakeWorld.BravoId, "PRICES");
        await PassAsync();
        Check.Equal("rejected", (await LogOfAsync(overLimit))?.Outcome, "an order by mail over the purchase limit");
        Check.That(RepliesTo(FakeWorld.BravoId, since).Any(m => m.Subject == string.Format(StoreText.SubjectOrderOverLimit, StoreName)
                                                             && m.Body.Contains(StoreText.OverLimitNotTaken, StringComparison.Ordinal)),
            "no word that the order is over the limit");
        Check.Equal("ok", (await LogOfAsync(limited))?.Outcome, "PRICES under a purchase limit");
        await UpdateStoreAsync(s => { s.LimitEnabled = false; s.BuyAssigneeId = 0; });
        since = SentCount;
        var closedOffer = MailIn(FakeWorld.CharlieId, "SELL", "Mineral Alpha 10");
        await PassAsync();
        Check.Equal(SalesText.MailStoreNoBuyAssignee, (await LogOfAsync(closedOffer))?.Detail, "an offer with nobody to contract to");
        Check.That(RepliesTo(FakeWorld.CharlieId, since).Any(m => m.Body.Contains(StoreText.OffersClosed, StringComparison.Ordinal)), "no word that offers are closed");
        await UpdateStoreAsync(s => s.BuyAssigneeId = FakeWorld.AlphaId);

        // ── A reply ESI refuses ──────────────────────────────────────────────
        world.MailBodyLimit = 40;
        var refused = MailIn(FakeWorld.BravoId, "PRICES");
        await PassAsync();
        world.MailBodyLimit = 10_000;
        var refusedLog = await LogOfAsync(refused);
        Check.Equal("failed", refusedLog?.Outcome, "a reply ESI refuses for its length");
        Check.Has(refusedLog?.Detail, "Maximum body length is 40", "the refusal in ESI's own words");
        since = SentCount;
        await PassAsync();
        Check.Equal(0, RepliesTo(FakeWorld.BravoId, since).Count, "a refused reply tried again");

        // ── The store closed: its mail left alone ────────────────────────────
        await UpdateStoreAsync(s => s.Enabled = false);
        var closed = MailIn(FakeWorld.BravoId, "PRICES");
        await PassAsync();
        Check.That(await LogOfAsync(closed) is null, "a closed store answered its mail");
        await UpdateStoreAsync(s => s.Enabled = true);

        // ── The Stores screen's own view of it ───────────────────────────────
        var vm = _vm;
        await Ui.Wait(vm.CheckMailCommand.Execute().ToTask(), "Check mail", 30);
        await Ui.Settle(300);
        Check.That(await LogOfAsync(closed) is not null, "Check mail on the reopened store left the waiting mail");
        Check.Equal(_storeMail.StatusText, vm.Status, "what Check mail says");
        Check.That(vm.Mails.Count > 10, $"the store's mail log shows {vm.Mails.Count} row(s)");
        Check.That(vm.Orders.Count > 0, "the store's orders are not on the screen");
    }

    // ── The EVE Mail screen ──────────────────────────────────────────────────

    private async Task EveMailAsync()
    {
        var vm = await Ui.OpenTool<EveMailViewModel>("eve_mail");
        if (vm is null) return;
        var composed = new List<ComposeMailArgs>();
        var answers = new Queue<ComposeMailResult?>();
        vm.ShowComposeDialog = a => { composed.Add(a); return Task.FromResult(answers.Count > 0 ? answers.Dequeue() : null); };

        // Compose, cancelled and then sent.
        var since = SentCount;
        await Ui.Wait(vm.ComposeCommand.Execute().ToTask(), "Compose, cancelled");
        Check.Equal(0, SentCount - since, "mails sent from a cancelled compose");
        Check.That(composed.Count == 1 && composed[0].Characters.Count >= 2, $"the compose dialog was offered {composed.FirstOrDefault()?.Characters.Count ?? 0} character(s)");

        answers.Enqueue(new ComposeMailResult
        {
            FromCharId = FakeWorld.AlphaId, Subject = "Made-up meeting", Body = "<b>Tomorrow</b>, same made-up place.",
            Recipients = [new EsiMailRecipientItem(FakeWorld.BravoId, "character"), new EsiMailRecipientItem(FakeWorld.CorpId, "corporation")],
        });
        await Ui.Wait(vm.ComposeCommand.Execute().ToTask(), "Compose and send");
        Check.Equal(CommsText.MailSent, vm.StatusText, "what sending says");
        SentMail? sent;
        lock (world.SentMail) sent = world.SentMail.LastOrDefault();
        Check.That(sent is { From: FakeWorld.AlphaId, Subject: "Made-up meeting" } && sent.Recipients.Count == 2
                   && sent.Body.Contains("Tomorrow", StringComparison.Ordinal), $"the mail ESI was given: {sent}");

        // The mail in Pilot Bravo's inbox, read on the screen, answered and sent on.
        await using (var db = await Ui.Db.CreateDbContextAsync())
            await _mail.FetchHeadersAsync(FakeWorld.BravoId, db, CancellationToken.None);
        vm.SelectedFolder = vm.Folders.First(f => f.LabelId == 1);
        vm.SelectedChar = vm.Characters.First(c => c.Id == FakeWorld.BravoId);
        await Ui.Wait(vm.LoadMailsAsync(), "reading Pilot Bravo's inbox");
        await Ui.Expect(() => !vm.IsLoading, "the inbox is still loading", 10);
        await Ui.Settle(500);
        var row = vm.Mails.FirstOrDefault(m => m.MailId == sent?.MailId);
        if (!Check.That(row is not null, $"the sent mail is not in Pilot Bravo's inbox ({vm.Mails.Count} mail(s))")) return;
        Check.Equal("Pilot Alpha", row!.FromText, "who the mail is from");
        vm.SelectedMail = row;
        await Ui.Expect(() => vm.BodyMarkup.Contains("Tomorrow", StringComparison.Ordinal), $"the body shown: '{vm.BodyMarkup}'", 10);

        answers.Enqueue(new ComposeMailResult
        {
            FromCharId = FakeWorld.BravoId, Subject = "RE: Made-up meeting", Body = "Agreed.",
            Recipients = [new EsiMailRecipientItem(FakeWorld.AlphaId, "character")],
        });
        await Ui.Wait(vm.ReplyCommand.Execute().ToTask(), "Reply");
        var replyArgs = composed.LastOrDefault();
        Check.Equal("RE: Made-up meeting", replyArgs?.InitialSubject, "the reply's subject");
        Check.Equal(FakeWorld.BravoId, replyArgs?.FromCharId ?? 0, "who the reply is from (the mailbox it came to)");
        Check.That(replyArgs?.InitialRecipients.Any(r => r.Id == FakeWorld.AlphaId) == true, "the reply is not addressed to the sender");
        Check.That(replyArgs?.InitialBody.Contains("Tomorrow", StringComparison.Ordinal) == true && replyArgs.InitialBody.Contains("Pilot Alpha", StringComparison.Ordinal),
            $"the reply does not quote the mail: '{replyArgs?.InitialBody}'");
        Check.That(!(replyArgs?.InitialBody.Contains("<b>", StringComparison.Ordinal) ?? true), "the quote keeps the markup");
        Check.Equal(CommsText.MailSent, vm.StatusText, "what sending the reply says");

        // A forward that ESI refuses.
        world.MailBodyLimit = 20;
        answers.Enqueue(new ComposeMailResult
        {
            FromCharId = FakeWorld.BravoId, Subject = "FW: Made-up meeting", Body = "Forwarded, with far too much said in it.",
            Recipients = [new EsiMailRecipientItem(FakeWorld.CharlieId, "character")],
        });
        await Ui.Wait(vm.ForwardCommand.Execute().ToTask(), "Forward");
        world.MailBodyLimit = 10_000;
        var fwd = composed.LastOrDefault();
        Check.Equal("FW: Made-up meeting", fwd?.InitialSubject, "the forward's subject");
        Check.Equal(0, fwd?.InitialRecipients.Count ?? -1, "recipients filled in on a forward");
        Check.Has(vm.StatusText, "Maximum body length is 20", "what a refused send says");
        Check.Equal("FW: Made-up meeting", EveMailViewModel.QuotedSubject("RE: Made-up meeting", forward: true), "forwarding a reply");
        Check.Equal("re: x", EveMailViewModel.QuotedSubject("re: x", forward: false), "replying to a reply");

        // The service's own refusals, before ESI.
        Check.Equal((false, "Subject is required."), await _mail.SendMailAsync(FakeWorld.AlphaId, " ", "x", [new(FakeWorld.BravoId, "character")]), "a mail with no subject");
        Check.Equal((false, "At least one recipient is required."), await _mail.SendMailAsync(FakeWorld.AlphaId, "x", "x", []), "a mail to nobody");
        var found = await _mail.ResolveRecipientAsync(FakeWorld.AlphaId, "pilot bravo");
        Check.That(found.Any(f => f.Id == FakeWorld.BravoId), $"looking up a recipient by name found: {string.Join(", ", found)}");
        Check.Equal(0, (await _mail.ResolveRecipientAsync(FakeWorld.AlphaId, "  ")).Count, "looking up a blank name");
    }
}
