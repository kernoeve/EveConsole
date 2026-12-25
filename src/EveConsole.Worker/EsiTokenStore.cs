using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Hosting;

/// <summary>Keeps what the SSO says of each owner's token, as the ESI client hears it.</summary>
public sealed class EsiTokenStore(EsiClient esiClient, IDbContextFactory<AppDbContext> dbs, AppErrorLogger errors)
{
    public void Connect()
    {
        // Record what each refreshed token actually grants. The stored scope list used to be
        // the set requested at login, which is a different thing: a login reusing an existing
        // SSO authorisation can return a token scoped to the earlier grant, and the UI would
        // still show every scope as held while ESI answered 401. Writing it on refresh rather
        // than only at login means characters authorised before this correct themselves, since
        // tokens renew lazily about every twenty minutes of use — no re-authorising needed.
        //
        // The refresh token comes along for the same reason: if the SSO ever hands back a new
        // one, the copy in the database is the only one that survives a restart.
        esiClient.AfterTokenRefreshed = async (ownerId, ownerType, scopes, refreshToken) =>
        {
            var joined = string.Join(' ', scopes);
            await using var db = await dbs.CreateDbContextAsync();

            if (ownerType == "corporation")
                await db.Corporations.Where(c => c.Id == (int)ownerId && c.GrantedScopes != joined)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.GrantedScopes, joined));
            else
                await db.Characters.Where(c => c.Id == ownerId && c.GrantedScopes != joined)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.GrantedScopes, joined));

            // ⚠️ Only a token that is present AND different: a reply without one must not
            // blank the stored token, and an owner already retired (RefreshToken "") must
            // not be quietly revived by a refresh that was in flight when it was.
            if (refreshToken.Length == 0) return;
            if (ownerType == "corporation")
                await db.Corporations.Where(c => c.Id == (int)ownerId && c.RefreshToken != "" && c.RefreshToken != refreshToken)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, refreshToken));
            else
                await db.Characters.Where(c => c.Id == ownerId && c.RefreshToken != "" && c.RefreshToken != refreshToken)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, refreshToken));
        };

        // A refresh token the SSO refuses (invalid_grant) is dead: expired, revoked on the
        // account's third-party page, or superseded. Retire it — clear it, so every roster
        // query drops the owner and nothing asks the SSO again — and keep the reason, which
        // is what Settings → ESI Tokens and the status bar show. One error-log entry says so
        // in words, in place of the 400 every poll used to write.
        esiClient.TokenRevoked = async (ownerId, ownerType, reason) =>
        {
            await using var db = await dbs.CreateDbContextAsync();

            string name;
            if (ownerType == "corporation")
            {
                name = await db.Corporations.Where(c => c.Id == (int)ownerId).Select(c => c.Name).FirstOrDefaultAsync() ?? ownerId.ToString();
                await db.Corporations.Where(c => c.Id == (int)ownerId)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, "")
                                                  .SetProperty(c => c.TokenError, reason));
            }
            else
            {
                name = await db.Characters.Where(c => c.Id == ownerId).Select(c => c.Name).FirstOrDefaultAsync() ?? ownerId.ToString();
                await db.Characters.Where(c => c.Id == ownerId)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, "")
                                                  .SetProperty(c => c.TokenError, reason));
            }

            errors.Log("EsiAuth", $"{ownerType} {name}",   // NOSONAR - Log on purpose: it starts the write and does not hold the handler for it.
                $"The SSO refused this {ownerType}'s refresh token; polling for it has stopped. Re-authorise it in Settings → ESI Tokens.",
                reason);
        };
    }
}
