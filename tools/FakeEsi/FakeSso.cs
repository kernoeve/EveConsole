using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace EveConsole.Tools.FakeEsi;

/// <summary>An access token the fake issued, and what it may do.</summary>
public sealed record FakeToken(string AccessToken, long CharacterId, bool IsCorporation, IReadOnlySet<string> Scopes, DateTimeOffset ExpiresAt);

/// <summary>A sign-in the fake knows: a refresh token and what it is good for.</summary>
public sealed class FakeAccount
{
    public required string RefreshToken { get; init; }
    public required long CharacterId { get; init; }
    public required string CharacterName { get; init; }

    /// <summary>Signed in with the corporation scopes, for a corporation's own token.</summary>
    public bool IsCorporation { get; init; }

    public required IReadOnlyList<string> Scopes { get; init; }

    /// <summary>How long each access token lives, in seconds: the SSO's is twenty minutes.</summary>
    public int ExpiresIn { get; init; } = 1200;

    /// <summary>A new refresh token to hand back from the first refresh on, as the SSO may. Both are
    /// accepted afterwards.</summary>
    public string? RotatesTo { get; init; }

    /// <summary>Refused as the SSO refuses a revoked token: 400 invalid_grant.</summary>
    public bool Revoked { get; init; }
}

/// <summary>
/// The EVE sign-in's token endpoint (login.eveonline.com/v2/oauth/token), for refresh tokens it was
/// told about. The access tokens it issues are JWTs with the claims the app reads — "sub" as
/// CHARACTER:EVE:{id} and "scp" — and a signature nobody checks, as the app checks none (JwtHelper).
/// </summary>
public sealed class FakeSso
{
    private readonly ConcurrentDictionary<string, FakeAccount> _accounts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, FakeToken> _issued = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(DateTimeOffset At, string RefreshToken, int Status)> _refreshes = new();
    private readonly ConcurrentDictionary<long, (long Corporation, long? Alliance)> _affiliation = new();

    /// <summary>The refreshes asked for, oldest first, and how each was answered.</summary>
    public IReadOnlyList<(DateTimeOffset At, string RefreshToken, int Status)> Refreshes => [.. _refreshes];

    public void Add(FakeAccount account)
    {
        _accounts[account.RefreshToken] = account;
        if (account.RotatesTo is { } next) _accounts[next] = account;
    }

    /// <summary>Which corporation and alliance a character is in, for the owner checks.</summary>
    public void Affiliate(long characterId, long corporationId, long? allianceId) =>
        _affiliation[characterId] = (corporationId, allianceId);

    public long? CorporationOf(long characterId) => _affiliation.TryGetValue(characterId, out var a) ? a.Corporation : null;
    public long? AllianceOf(long characterId) => _affiliation.TryGetValue(characterId, out var a) ? a.Alliance : null;

    public FakeToken? Lookup(string accessToken) => _issued.TryGetValue(accessToken, out var t) ? t : null;

    /// <summary>The token endpoint on <paramref name="web"/>.</summary>
    public void Install(FakeWeb web) =>
        web.Map(FakeWeb.LoginHost, HttpMethod.Post, "v2/oauth/token", FakeAuth.None, null, Token);

    private FakeResponse Token(FakeCall call)
    {
        var form = call.Body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')),
                          p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "", StringComparer.Ordinal);

        form.TryGetValue("grant_type", out var grant);
        form.TryGetValue("refresh_token", out var refresh);
        refresh ??= "";

        FakeResponse Refuse(string error, string why)
        {
            _refreshes.Enqueue((call.At, refresh, 400));
            return new FakeResponse
            {
                Status = 400, CacheSeconds = 0,
                Body = JsonSerializer.Serialize(new { error, error_description = why }),
            };
        }

        if (grant != "refresh_token") return Refuse("unsupported_grant_type", "Only refresh tokens are answered here.");
        if (!_accounts.TryGetValue(refresh, out var account) || account.Revoked)
            return Refuse("invalid_grant", "Invalid refresh token. Token missing/expired.");

        var expires = call.At.AddSeconds(account.ExpiresIn);
        var access  = Jwt(account, call.At, expires);
        _issued[access] = new FakeToken(access, account.CharacterId, account.IsCorporation,
                                        account.Scopes.ToHashSet(StringComparer.Ordinal), expires);
        _refreshes.Enqueue((call.At, refresh, 200));

        return new FakeResponse
        {
            CacheSeconds = 0,
            Body = JsonSerializer.Serialize(new
            {
                access_token  = access,
                expires_in    = account.ExpiresIn,
                token_type    = "Bearer",
                refresh_token = account.RotatesTo ?? account.RefreshToken,
            }),
        };
    }

    private int _serial;

    private string Jwt(FakeAccount account, DateTimeOffset issued, DateTimeOffset expires)
    {
        static string B64(string json) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header  = JsonSerializer.Serialize(new { alg = "RS256", kid = "JWT-Signature-Key", typ = "JWT" });
        var payload = JsonSerializer.Serialize(new
        {
            scp   = account.Scopes,
            jti   = $"fake-{Interlocked.Increment(ref _serial)}",
            kid   = "JWT-Signature-Key",
            sub   = $"CHARACTER:EVE:{account.CharacterId}",
            azp   = "fake-client",
            tenant = "tranquility",
            tier  = "live",
            region = "world",
            aud   = new[] { "fake-client", "EVE Online" },
            name  = account.CharacterName,
            owner = $"fake-owner-{account.CharacterId}",
            exp   = expires.ToUnixTimeSeconds(),
            iat   = issued.ToUnixTimeSeconds(),
            iss   = "https://login.eveonline.com",
        });
        return $"{B64(header)}.{B64(payload)}.{B64("not-a-signature")}";
    }
}
