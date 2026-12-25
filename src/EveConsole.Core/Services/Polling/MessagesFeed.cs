using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Notifications and EVE mail.
/// </summary>
public sealed class MessagesFeed(EsiClient esi, EveMailService mailService)
{
    public async Task<PollingResult> FetchNotificationsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiNotificationData>>(charId,
            $"characters/{charId}/notifications/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existingIds = await db.EsiNotifications
            .Where(n => n.CharacterId == charId)
            .Select(n => n.NotificationId)
            .ToHashSetAsync(ct);

        var newNotifs = r.Data!
            .Where(n => !existingIds.Contains(n.NotificationId))
            .Select(n => new CharacterNotification
            {
                NotificationId = n.NotificationId,
                CharacterId    = charId,
                Type           = n.Type,
                SenderId       = n.SenderId,
                SenderType     = n.SenderType,
                Timestamp      = n.Timestamp,
                IsRead         = n.IsRead ?? false,
                Text           = n.Text,
            });

        db.EsiNotifications.AddRange(newNotifs);
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchMailAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var headersResult = await mailService.FetchHeadersAsync(charId, db, ct);
        if (!headersResult.Success) return headersResult;
        return await mailService.FetchLabelsAsync(charId, db, ct);
    }
}
