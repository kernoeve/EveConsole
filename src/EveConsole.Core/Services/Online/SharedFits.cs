using EveConsole.Localization;

namespace EveConsole.Services.Online;

/// <summary>A shared fit in a list, and the server it is on.</summary>
public sealed record SharedFit(OnlineServer Server, ListedDocument Document)
{
    /// <summary>What <see cref="SharedFits.ReadAsync"/> reads it by.</summary>
    public string Reference => OnlineServers.Reference(Server, Document.Id);

    /// <summary>The ship it is for: what it is linked to first. 0 when it names none.</summary>
    public int Ship => (int)(Document.Subjects.FirstOrDefault(s => s.Kind == OnlineSubject.Type)?.Id ?? 0);
}

/// <summary>Shared fits as a list has them, and whether there are more than were read.</summary>
public sealed record SharedFitList(IReadOnlyList<SharedFit> Fits, bool More, string? Error);

/// <summary>
/// The fits everybody has shared, on every server signed in to, for the picker a fit is opened from.
///
/// <para>⚠️ Written by strangers: a fit is only ever read as EFT text, and only once it is chosen.</para>
/// </summary>
public class SharedFits(OnlineServers servers, GameData game)
{
    private const int MostPages = 4;

    /// <summary>The newest. None, and no error, while signed out.</summary>
    public async Task<SharedFitList> NewestAsync(CancellationToken ct = default)
    {
        var read = await Task.WhenAll((await servers.SignedInAsync(ct)).Select(s => NewestAsync(s, ct)));
        return new([.. read.SelectMany(r => r.Fits)], read.Any(r => r.More), read.Select(r => r.Error).FirstOrDefault(e => e is not null));
    }

    private static async Task<SharedFitList> NewestAsync(ServerConnection from, CancellationToken ct)
    {
        var fits = new List<SharedFit>();
        string? cursor = null;
        for (var page = 0; page < MostPages; page++)
        {
            var answer = await from.Community.DocumentsAsync(new DocumentQuery(OnlineDocumentType.Fit, Cursor: cursor), ct);
            if (answer.Value is not { } read) return new(fits, false, answer.Error);
            fits.AddRange(read.Documents.Select(d => new SharedFit(from.Server, d)));
            if ((cursor = read.NextCursor) is null) break;
        }
        return new(fits, cursor is not null, null);
    }

    /// <summary>The newest whose title holds the text, and those of the ship when it is a ship's whole name:
    /// for what <see cref="NewestAsync"/> did not reach.</summary>
    public async Task<IReadOnlyList<SharedFit>> FindAsync(string text, CancellationToken ct = default)
    {
        var typed = text.Trim();
        if (typed.Length < 2) return [];
        DocumentQuery byTitle = new(OnlineDocumentType.Fit, Text: typed);
        DocumentQuery? ofShip = null;
        if (await game.FindItemsAsync(typed, ItemsOffered.Any, 1, ct) is [var ship] && (GameData.Rank(ship.Name, typed) == 0 || GameData.Rank(ship.Shown, typed) == 0))
            ofShip = new(OnlineDocumentType.Fit, new OnlineSubject(OnlineSubject.Type, ship.TypeId));

        var found = await Task.WhenAll((await servers.SignedInAsync(ct)).Select(async s =>
        {
            var titled = await s.Community.DocumentsAsync(byTitle, ct);
            var hulls  = ofShip is null ? null : await s.Community.DocumentsAsync(ofShip, ct);
            return (titled.Value?.Documents ?? []).UnionBy(hulls?.Value?.Documents ?? [], d => d.Id).Select(d => new SharedFit(s.Server, d));
        }));
        return [.. found.SelectMany(f => f)];
    }

    /// <summary>One of them, with its EFT text.</summary>
    public async Task<OnlineAnswer<OnlineDocument>> ReadAsync(string reference, CancellationToken ct = default) =>
        await servers.FindAsync(reference, ct) is var (server, id)
            ? await server.Community.DocumentAsync(id, ct)
            : new(null, CommunityText.ErrNotThere);
}
