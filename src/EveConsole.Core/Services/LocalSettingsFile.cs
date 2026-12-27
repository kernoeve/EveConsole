using System.Text.Json;

namespace EveConsole.Services;

/// <summary>
/// One small settings file of this PC's own, beside the others, for a server EVE Console runs here.
///
/// <para>⚠️ This PC's, not the database's. Another client on the same database is another machine, and turning a server on
/// here must not open a port there.</para>
///
/// <para>The app and a background service on this PC share the file, so it is read again whenever it has changed.</para>
/// </summary>
/// <param name="name">The file's name.</param>
/// <param name="none">What stands when there is no file, or none that can be read. ⚠️ Closed: a file that cannot be read
/// says nothing about who may come in.</param>
/// <param name="whole">Whether what was read has all it must.</param>
public sealed class LocalSettingsFile<T>(string name, T none, Func<T, bool> whole, AppErrorLogger errors) where T : class
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private string FilePath => Path.Combine(AppConfig.AppDataDir, name);

    private readonly T _none = none;
    private readonly Lock _gate = new();
    private T _saved = none;
    private DateTime _readAt = DateTime.MinValue;

    /// <summary>Changed from here; a server also looks for itself, for a change made by another process.</summary>
    public event Action? Changed;

    public T Current
    {
        get
        {
            lock (_gate)
            {
                var written = File.GetLastWriteTimeUtc(FilePath);   // a year in the past when there is no file
                if (written == _readAt) return _saved;
                try
                {
                    _saved  = File.Exists(FilePath) && JsonSerializer.Deserialize<T>(File.ReadAllText(FilePath)) is { } read && whole(read) ? read : _none;
                    _readAt = written;
                }
                catch (IOException) { /* NOSONAR - being replaced by the other process this moment; what was read last stands until the next look */ }
                catch (Exception ex) when (ex is JsonException or UnauthorizedAccessException)
                {
                    _saved  = _none;
                    _readAt = written;
                    errors.Log(nameof(LocalSettingsFile<>), $"reading {name}", ex);
                }
                return _saved;
            }
        }
    }

    public void Change(Func<T, T> change)
    {
        lock (_gate)
        {
            var next = change(Current);
            var tmp = FilePath + ".tmp";
            Directory.CreateDirectory(AppConfig.AppDataDir);
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, JsonOpts));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            // ⚠️ Always later than the one it replaces. The other process goes by this time, and the clock behind it moves
            // in steps: two changes within one of them had the same, and the second was never seen there.
            if (File.GetLastWriteTimeUtc(tmp) <= _readAt) File.SetLastWriteTimeUtc(tmp, _readAt.AddMilliseconds(1));
            File.Move(tmp, FilePath, overwrite: true);
            _saved  = next;
            _readAt = File.GetLastWriteTimeUtc(FilePath);
        }
        Changed?.Invoke();
    }
}
