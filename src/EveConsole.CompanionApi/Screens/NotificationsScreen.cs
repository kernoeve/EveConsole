using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The game's notifications to the user's characters, the newest first.</summary>
public sealed class NotificationsScreen(NotificationLog log, OwnerDirectory owners, ContractNameResolver names) : ICompanionScreen
{
    private const int Most = 100;

    public string Id   => "notifications";
    public string Name => ShellText.NavNotifications;
    public string Icon => "bell";
    public string Heading => ShellText.NavGroupCommunication;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var unread = ask.Show == "unread";
        var page   = await log.PageAsync(new(UnreadOnly: unread), "\"Timestamp\" DESC, \"NotificationId\" DESC", [], 1, Most, ct).ConfigureAwait(false);
        var mine   = (await owners.CharactersAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.Name);
        var to     = page.Recipients.ToLookup(r => r.NotificationId, r => mine.GetValueOrDefault(r.CharacterId) ?? string.Format(CorpText.FallbackCharacterName, r.CharacterId));
        var bodies = await NotificationBody.BuildManyAsync([.. page.Rows.Select(n => (n.Type, n.Text))], names, log).ConfigureAwait(false);
        return Say.Listed(new(AppClock.UtcNow, [], Show: unread ? "unread" : "all", Find: "here", Empty: CommsText.NotifNoneMatch,
                Note: page.Total > Most ? string.Format(PhoneText.OnlyFirst, Most, page.Total) : null,
                Choices: [new("all", CorpText.KillTabAll), new("unread", Say.Count(CommsText.NotifUnread, page.Unread))]),
            page.Rows.Zip(bodies).ToList(), n => Row(n.First, n.Second, [.. to[n.First.NotificationId]]));
    }

    private static ScreenRow Row(CharacterNotification n, NotificationLayout body, List<string> to)
    {
        var recipient = to.Count == 1 ? to[0] : null;
        var brief     = NotificationBrief.For(n.Type, body, recipient is null ? null : new() { Text = recipient }).Select(l => string.Join(' ', l.Parts.Select(p => p.Text)));
        var picture   = NotificationSummary.Icon(n.Type, n.SenderId, n.SenderType, NotificationSummary.Parse(n.Text)).Path;
        return new(NotificationTitles.For(n.Type), Say.Lines([.. brief, recipient]), Under: Say.When(n.Timestamp), Tone: n.IsRead ? "dim" : null, Picture: Path(picture),
            More: Say.Filled(
            [
                Say.Text("", body.Summary),
                Say.Facts("", [.. body.Fields.Select(f => (f.Label, (string?)string.Join('\n', f.Values.Select(v => v.Text))))]),
                .. body.Tables.Select(t => new ScreenSection(t.Title, [.. t.Rows.Select(r => new ScreenRow(r.Cell1.Text, Value: r.Cell2?.Text, Under: r.Cell3?.Text, Picture: Path(r.Cell1.IconUrl)))])),
                .. body.Notes.Select(f => Say.Text(f.Label, f.Values.Select(v => v.Text))),
                body.IsEmpty ? Say.Text("", CommsText.NoFurtherDetails) : null,
                Say.Facts("", (CommsText.ColDate, Say.When(n.Timestamp)), (CommsText.ColCharacter, string.Join('\n', to))),
            ]));
    }

    /// <summary>The phone asks for the size it has room for.</summary>
    private static string? Path(string? picture) => string.IsNullOrEmpty(picture) ? null : picture.Split('?')[0];
}
