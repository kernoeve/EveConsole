using System.Collections.Concurrent;

namespace EveConsole.Services.Polling;

/// <summary>What the poll loop and the feeds tell each other. In memory: a restart starts over.</summary>
public sealed class PollingState
{
    /// <summary>Character id to name, for the activity log.</summary>
    public ConcurrentDictionary<long, string> PilotNames { get; } = new();

    /// <summary>Whether each character was logged in when last asked.</summary>
    public ConcurrentDictionary<long, bool> Online { get; } = new();

    /// <summary>(characterId, endpointKey) pairs already fetched since startup, of those only polled while online.</summary>
    public ConcurrentDictionary<(long, string), bool> OfflineFixTaken { get; } = new();

    /// <summary>Characters this pass saw undock, until the pass is over.</summary>
    public ConcurrentDictionary<long, bool> UndockSeen { get; } = new();

    /// <summary>Characters this pass saw change system or undock, until the pass is over.</summary>
    public ConcurrentDictionary<long, bool> MoveSeen { get; } = new();

    /// <summary>
    /// The last ETag each endpoint gave us, so the next call can ask "has this changed?" rather than fetch it again.
    /// Here rather than passed to the handlers: threading an argument through all of them would touch every endpoint to
    /// serve the few that send long cache headers.
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _etags = new();

    /// <summary>The stored ETag for a call, or null when there is none yet.</summary>
    public string? ETagFor(string callKey) => _etags.GetValueOrDefault(callKey);

    public void KeepETag(string callKey, string tag) => _etags[callKey] = tag;
}
