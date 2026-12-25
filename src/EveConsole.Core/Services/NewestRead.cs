namespace EveConsole.Services;

/// <summary>
/// Keeps reads that can overlap in the order they were started: one that finishes after a newer one
/// has been shown is dropped, so an old list never replaces a newer one. A newer read that fails
/// drops nothing.
/// </summary>
public sealed class NewestRead
{
    private int _started;
    private int _shown;

    /// <summary>Before reading. The number goes to <see cref="Take"/> with what was read.</summary>
    public int Start() => Interlocked.Increment(ref _started);

    /// <summary>True if what this read found may be shown. Call it where it is shown, always on the same thread.</summary>
    public bool Take(int read)
    {
        if (read < _shown) return false;
        _shown = read;
        return true;
    }
}
