using EveConsole.Api;
using EveConsole.Data;

namespace EveConsole.Services.Polling;

/// <summary>How one poll of one endpoint went.</summary>
public record PollingResult(
    bool    Success,
    int     StatusCode,
    string? ErrorMessage       = null,
    string? RateLimitGroup     = null,
    int?    RateLimitRemaining = null,
    int?    RetryAfterSeconds  = null,
    int?    ErrorLimitRemain   = null,
    int?    ErrorLimitReset    = null,
    /// <summary>When the server says its copy goes stale. Drives when this is next polled.</summary>
    DateTimeOffset? Expires    = null,
    /// <summary>The server's ETag, sent back as If-None-Match on the next call.</summary>
    string? ETag               = null,
    /// <summary>No request was made: the client was standing down. Not logged, not recorded, still owed.</summary>
    bool    NotSent            = false)
{
    public static PollingResult From<T>(EsiCallResult<T> r) =>
        new(r.IsSuccess, r.StatusCode,
            r.IsSuccess ? null : r.Error,
            r.RateLimitGroup, r.RateLimitRemaining, r.RetryAfterSeconds,
            r.ErrorLimitRemain, r.ErrorLimitReset, r.Expires, r.ETag, r.NotSent);
}

public record EndpointInfo(string Key, string DisplayName, int MinSeconds, int DefaultSeconds);

/// <summary>An endpoint the poll loop calls for each character, or each corporation.</summary>
public sealed record PolledEndpoint(
    string Key,
    int    MinCacheSeconds,
    int    DefaultIntervalSeconds,
    Func<long, AppDbContext, CancellationToken, Task<PollingResult>> Handler);
