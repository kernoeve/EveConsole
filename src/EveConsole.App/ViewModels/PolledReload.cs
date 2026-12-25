namespace EveConsole.ViewModels;

/// <summary>
/// Reads a tool's list again when a poll has brought something it shows: a moment after, so the
/// polls of several characters make one read, and only while the tool is open. What came in while
/// it was closed is read as it opens. Used on the UI thread.
/// </summary>
public sealed class PolledReload(Func<Task> reload)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    private bool _waiting;
    private bool _missed;

    public void Polled(bool open)
    {
        if (open) _ = SoonAsync();
        else      _missed = true;
    }

    public void Opened()
    {
        if (!_missed) return;
        _missed = false;
        _ = reload();
    }

    private async Task SoonAsync()
    {
        if (_waiting) return;
        _waiting = true;
        await Task.Delay(Wait);
        _waiting = false;   // before the read: what comes in during it is read again
        await reload();
    }
}
