using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>EVE mail, each once however many of the user's characters it reached. Only read here: opening one doesn't mark it read in the game.</summary>
public sealed class MailScreen(EveMailService mail, OwnerDirectory owners) : ICompanionScreen
{
    private const int Most = 200;
    private const string All = "all", Unread = "unread", Inbox = "inbox", Sent = "sent", Corporation = "corp", Alliance = "alliance";

    public string Id   => "mail";
    public string Name => ShellText.NavEveMail;
    public string Icon => "mail";
    public string Heading => ShellText.NavGroupCommunication;

    private static int? Folder(string? show) => show switch { Unread => EveMailService.UnreadFolder, Inbox => 1, Sent => 2, Corporation => 4, Alliance => 8, _ => null };

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var characters = await owners.CharactersAsync(ct).ConfigureAwait(false);
        List<long> ids = [.. characters.Select(c => c.Id)];
        if (ask.Page is { } page) return await OneAsync(ids, characters, page, ct).ConfigureAwait(false);

        var show   = Folder(ask.Show) is null ? All : ask.Show;
        var mails  = await mail.GetMailsAsync(null, ids, Folder(show), ct).ConfigureAwait(false);
        var unread = await mail.CountUnreadAsync(ct).ConfigureAwait(false);
        return Say.Listed(new(AppClock.UtcNow, [], Show: show, Find: "here", Empty: PhoneText.MailNone, Note: mails.Count > Most ? string.Format(PhoneText.NewestOnly, Most) : null,
            Choices: [new(All, CommsText.MailFolderAll), new(Unread, unread > 0 ? Say.Count(CommsText.MailFolderUnread, unread) : CommsText.MailFolderUnread), new(Inbox, CommsText.MailFolderInbox), new(Sent, CommsText.MailFolderSent), new(Corporation, CommsText.MailFolderCorp), new(Alliance, CommsText.MailFolderAlliance)]),
            mails.Take(Most), m => new(m.Subject.Length > 0 ? m.Subject : "—", m.FromName, Under: Say.When(m.Timestamp), Tone: m.IsRead ? "dim" : null, Picture: Say.Portrait(m.FromId),
                Opens: string.Create(CultureInfo.InvariantCulture, $"mail/{m.MailId}")));
    }

    private async Task<ScreenReply> OneAsync(List<long> ids, List<OwnCharacter> characters, string page, CancellationToken ct)
    {
        if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || await mail.FindAsync(id, ids, ct).ConfigureAwait(false) is not { } m) throw new GoneException();
        var body = EveMailMarkup.ToPlainText(await mail.GetRawBodyAsync(m.CharacterId, id, ct).ConfigureAwait(false));
        return new(AppClock.UtcNow, Say.Filled(
        [
            new("", [new(m.FromName, Under: Say.When(m.Timestamp), Picture: Say.Portrait(m.FromId))]),
            Say.Text("", body.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            Say.Facts("", (CommsText.ToLabel.TrimEnd(':'), m.RecipientSummary), (CommsText.Character, characters.Find(c => c.Id == m.CharacterId)?.Name)),
        ]), Title: m.Subject);
    }
}
