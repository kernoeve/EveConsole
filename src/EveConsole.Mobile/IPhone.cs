using EveConsole.Companion;

namespace EveConsole.Mobile;

/// <summary>What only the phone's own system can do. Android's is in EveConsole.Android.</summary>
public interface IPhone
{
    /// <summary>Made on first use, in the system's key store.</summary>
    IDeviceKey Key { get; }
    /// <summary>What the PC's list calls it.</summary>
    string Name { get; }
    /// <summary>"Android 16".</summary>
    string Platform { get; }
    /// <summary>A folder no other app can read.</summary>
    string DataFolder { get; }

    /// <summary>What the camera read, or null when the user gave up.</summary>
    Task<string?> ScanAsync(string prompt);

    /// <summary>In the phone's browser. False when it has none.</summary>
    bool OpenPage(Uri address);

    /// <summary>It is on another network than before, or on one again. From whichever thread.</summary>
    event Action? Moved;

    // ── Its lock ──

    /// <summary>Whether the phone has a lock of its own, which this app can ask for too.</summary>
    bool CanLock { get; }
    /// <summary>Has its owner show a finger, their face or the phone's PIN. False when they would not or could not.</summary>
    Task<bool> UnlockAsync(string title);

    // ── Notifications ──

    /// <summary>Whether the phone shows any of this app's.</summary>
    bool CanNotify { get; }
    /// <summary>Asks its owner to let it. False when they would not, or have said no before and are not asked again.</summary>
    Task<bool> AllowNotifyAsync();
    /// <summary>Keeps <see cref="NewsWatch"/> going while the app is not open, or no longer. Asked again, it begins anew.</summary>
    void Watch(bool on);
    /// <summary>Whether the phone shows a notification of its own for as long as that goes on.</summary>
    bool ShowsWatching { get; }
    /// <summary>Opens the phone's own page where its owner can have that one hidden. No app may do it for them.</summary>
    void OpenWatching();
    /// <summary>From whichever thread.</summary>
    void Notify(NewsItem news);
    /// <summary>Takes back what it said about this, if it still stands there. From whichever thread.</summary>
    void TakeBack(string newsId);
}
