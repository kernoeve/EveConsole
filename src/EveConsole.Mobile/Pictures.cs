using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;

namespace EveConsole.Mobile;

/// <summary>Portraits, logos and items, straight from EVE's image server, which is told nothing but which picture. Kept on the phone for when it is offline.</summary>
internal static partial class Pictures
{
    private const int Most = 400;
    private static readonly TimeSpan GoodFor = TimeSpan.FromDays(30);

    private static readonly HttpClient Http = new() { BaseAddress = new("https://images.evetech.net/"), Timeout = TimeSpan.FromSeconds(20) };
    private static readonly Dictionary<string, Task<Bitmap?>> Known = [];

    /// <summary>For the check of these screens, which asks nobody on the internet anything.</summary>
    internal static bool Off { get; set; }
    internal static string? Folder { get; set; }

    [GeneratedRegex("^[a-z]{1,20}/[0-9]{1,20}/[a-z]{1,20}$")]
    private static partial Regex Path { get; }

    /// <summary>From the screen's thread. Null where there is none to be had: it is decoration, and asked for again next time.</summary>
    /// <param name="path">As the image server has it: types/34/icon. ⚠️ Comes from the PC, and is a file's name here too: anything else is refused.</param>
    public static async Task<Bitmap?> OfAsync(string path)
    {
        if (Off || !Path.IsMatch(path)) return null;
        if (Known.Count > Most) Known.Clear();   // those on screen are kept by the screen
        if (!Known.TryGetValue(path, out var loading)) Known[path] = loading = Task.Run(() => LoadAsync(path));
        var picture = await loading;
        if (picture is null) Known.Remove(path);
        return picture;
    }

    private static async Task<Bitmap?> LoadAsync(string path)
    {
        var file = Folder is { } folder ? System.IO.Path.Combine(folder, path.Replace('/', '-') + ".img") : null;
        try
        {
            if (file is not null && File.Exists(file) && File.GetLastWriteTimeUtc(file) > AppClock.UtcNow.UtcDateTime - GoodFor) return new Bitmap(file);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { /* NOSONAR - half-written: fetched again below */ }
        try
        {
            var bytes = await Http.GetByteArrayAsync(new Uri(path + "?size=128", UriKind.Relative)).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes);
            var picture = new Bitmap(stream);
            if (file is not null) Keep(file, bytes);
            return picture;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or ArgumentException) { return null; }
    }

    private static void Keep(string file, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* NOSONAR - a full phone: fetched again next time */ }
    }
}
