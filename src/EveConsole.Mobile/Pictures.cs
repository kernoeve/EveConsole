using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using EveConsole.Companion;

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

    // ── From the PC ──────────────────────────────────────────────────────────

    private const string Said = "said-";
    /// <summary>So many of them are kept on the phone, those last fetched.</summary>
    private const int MostSaid = 200;
    /// <summary>No phone draws a wider one, and some cannot.</summary>
    private const int MostWidth = 4096;
    private static readonly SemaphoreSlim AtOnce = new(3, 3);

    /// <summary>A picture in one of the PC's screens, from the screen's thread; null when it cannot be had.</summary>
    /// <param name="whole">As it is, for looking at closely: fetched anew each time, and not kept.</param>
    public static async Task<Bitmap?> OfAsync(CompanionClient client, string screen, string of, bool whole)
    {
        if (whole) return await Task.Run(() => FetchAsync(client, screen, of, null));
        // ⚠️ What it is called comes from the PC, and is no file's name as it is.
        var name = Said + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{client.Server.Key}\n{screen}\n{of}")))[..32];
        if (Known.Count > Most) Known.Clear();
        if (!Known.TryGetValue(name, out var loading)) Known[name] = loading = Task.Run(() => FetchAsync(client, screen, of, Folder is { } folder ? System.IO.Path.Combine(folder, name + ".img") : null));
        var picture = await loading;
        if (picture is null) Known.Remove(name);
        return picture;
    }

    private static async Task<Bitmap?> FetchAsync(CompanionClient client, string screen, string of, string? file)
    {
        if (file is not null && Read(file, TimeSpan.MaxValue) is { } kept) return kept;
        await AtOnce.WaitAsync().ConfigureAwait(false);
        try
        {
            var bytes = await client.ImageAsync(screen, of, whole: file is null).ConfigureAwait(false);
            var picture = Made(bytes);
            if (file is null) return picture;
            Keep(file, bytes);
            foreach (var old in new DirectoryInfo(System.IO.Path.GetDirectoryName(file)!).GetFiles(Said + "*").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MostSaid)) old.Delete();
            return picture;
        }
        catch (Exception ex) when (ex is CompanionException or IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        finally { AtOnce.Release(); }
    }

    private static Bitmap Made(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var picture = new Bitmap(stream);
        if (picture.PixelSize.Width <= MostWidth) return picture;
        picture.Dispose();
        stream.Position = 0;
        return Bitmap.DecodeToWidth(stream, MostWidth);
    }

    // ── From EVE's image server ──────────────────────────────────────────────

    private static Bitmap? Read(string file, TimeSpan goodFor)
    {
        try { return File.Exists(file) && (goodFor == TimeSpan.MaxValue || File.GetLastWriteTimeUtc(file) > AppClock.UtcNow.UtcDateTime - goodFor) ? new Bitmap(file) : null; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; /* NOSONAR - half-written: fetched again */ }
    }

    private static async Task<Bitmap?> LoadAsync(string path)
    {
        var file = Folder is { } folder ? System.IO.Path.Combine(folder, path.Replace('/', '-') + ".img") : null;
        if (file is not null && Read(file, GoodFor) is { } kept) return kept;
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
