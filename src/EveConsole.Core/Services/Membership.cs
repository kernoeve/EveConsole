using EveConsole.Api;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Which corporation and alliance each of our characters is in now.</summary>
internal static class Membership
{
    /// <summary>
    /// Asks ESI's public affiliation call and stores what changed. False when it did not answer, and
    /// what is on record stays.
    ///
    /// <para>⚠️ Both were only recorded when a character was authorised. A corporation that joined or
    /// left an alliance since had every pilot asking for the old one's contacts, a 403 each time, while
    /// the new one's standings were never read and the map went on by the old one's. So the contacts of
    /// an alliance none of ours is in any more go too: standings count whoever set them.</para>
    /// </summary>
    public static async Task<bool> UpdateAsync(AppDbContext db, EsiClient esi, CancellationToken ct)
    {
        var characters = await db.Characters.ToListAsync(ct);
        if (characters.Count == 0) return true;

        var found = await esi.GetAffiliationsAsync([.. characters.Select(c => c.Id)], ct);
        if (found.Count == 0) return false;

        var now = found.ToDictionary(f => f.CharacterId);
        foreach (var c in characters)
        {
            if (!now.TryGetValue(c.Id, out var f)) continue;
            if (c.CorporationId != f.CorporationId) c.CorporationId = (int)f.CorporationId;
            if (c.AllianceId    != f.AllianceId)    c.AllianceId    = (int?)f.AllianceId;
        }
        await db.SaveChangesAsync(ct);

        var alliances = characters.Where(c => c.AllianceId is > 0).Select(c => (long)c.AllianceId!.Value).Distinct().ToList();
        await db.EsiContacts.Where(c => c.OwnerType == "alliance" && !alliances.Contains(c.OwnerId)).ExecuteDeleteAsync(ct);
        return true;
    }
}
