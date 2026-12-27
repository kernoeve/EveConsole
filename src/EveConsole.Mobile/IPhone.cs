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
}
