namespace EveConsole.Services.Online;

/// <summary>Shared fits as a list has them, and whether there are more than were read.</summary>
public sealed record SharedFitList(IReadOnlyList<ListedDocument> Fits, bool More, string? Error);

/// <summary>
/// The fits everybody has shared, for the picker a fit is opened from.
///
/// <para>⚠️ Written by strangers: a fit is only ever read as EFT text, and only once it is chosen.</para>
/// </summary>
public class SharedFits(CommunityService community, GameData game)
{
    private const int MostPages = 4;

    /// <summary>The newest. None, and no error, while signed out.</summary>
    public async Task<SharedFitList> NewestAsync(CancellationToken ct = default)
    {
        if (await community.AccountAsync(ct) is null) return new([], false, null);

        var fits = new List<ListedDocument>();
        string? cursor = null;
        for (var page = 0; page < MostPages; page++)
        {
            var answer = await community.DocumentsAsync(new DocumentQuery(OnlineDocumentType.Fit, Cursor: cursor), ct);
            if (answer.Value is not { } read) return new(fits, false, answer.Error);
            fits.AddRange(read.Documents);
            if ((cursor = read.NextCursor) is null) break;
        }
        return new(fits, cursor is not null, null);
    }

    /// <summary>The newest whose title holds the text, and those of the ship when it is a ship's whole name:
    /// for what <see cref="NewestAsync"/> did not reach.</summary>
    public async Task<IReadOnlyList<ListedDocument>> FindAsync(string text, CancellationToken ct = default)
    {
        var typed = text.Trim();
        if (typed.Length < 2) return [];
        var found = (await community.DocumentsAsync(new DocumentQuery(OnlineDocumentType.Fit, Text: typed), ct)).Value?.Documents ?? [];

        if (await game.FindItemsAsync(typed, ItemsOffered.Any, 1, ct) is [var ship] && (GameData.Rank(ship.Name, typed) == 0 || GameData.Rank(ship.Shown, typed) == 0))
        {
            var about = new OnlineSubject(OnlineSubject.Type, ship.TypeId);
            var ofShip = (await community.DocumentsAsync(new DocumentQuery(OnlineDocumentType.Fit, about), ct)).Value?.Documents ?? [];
            found = [.. found.UnionBy(ofShip, d => d.Id)];
        }
        return found;
    }

    /// <summary>One of them, with its EFT text.</summary>
    public Task<OnlineAnswer<OnlineDocument>> ReadAsync(string id, CancellationToken ct = default) => community.DocumentAsync(id, ct);

    /// <summary>The ship a shared fit is for: what it is linked to first. 0 when it names none.</summary>
    public static int ShipOf(ListedDocument fit) => (int)(fit.Subjects.FirstOrDefault(s => s.Kind == OnlineSubject.Type)?.Id ?? 0);
}
