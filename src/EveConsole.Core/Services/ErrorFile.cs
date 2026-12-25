namespace EveConsole.Services;

/// <summary>
/// The errors in a plain text file, beside the error log's table.
///
/// <para>⚠️ That table is in the database, so the one failure it can never hold is "cannot reach the database" — the
/// one most worth hearing about. Everything the error log is given as an error or a warning comes here as well,
/// whether or not the table took it, on every client.</para>
///
/// <para>In the app's data folder; a Windows service's is in its machine-wide one, with its other log.</para>
/// </summary>
public static class ErrorFile
{
    public static string FilePath => Path.Combine(AppRuntime.IsService ? MachineConfig.Folder : AppConfig.AppDataDir, "errors.log");

    /// <summary>
    /// ⚠️ Kept to two files of this size. A fault that repeats every few seconds would otherwise fill a disk in the
    /// background, of someone who has no idea the file is there.
    /// </summary>
    private const long MaxBytes = 1024 * 1024;

    private static readonly Lock Gate = new();

    /// <summary>⚠️ Off until the app itself starts: a check or a test that logs an error must not write in the user's own folder.</summary>
    public static bool On { get; set; }

    public static void Write(string source, string context, string message, string? details = null, string kind = "error")
    {
        if (!On) return;

        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {kind}  [{source}] {context}: {message}"
                 + (string.IsNullOrWhiteSpace(details) ? "" : $"{Environment.NewLine}    {Indented(details)}")
                 + Environment.NewLine;
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) File.Move(path, path + ".1", overwrite: true);

                // Shared: the desktop app and a worker beside it may have the same folder.
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                file.Write(System.Text.Encoding.UTF8.GetBytes(line));
            }
        }
        catch { /* the log of last resort: nowhere is left to say it */ }
    }

    private static string Indented(string details) =>
        details.Trim().Replace("\r\n", "\n").Replace("\n", Environment.NewLine + "    ");
}
