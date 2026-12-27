using Avalonia.Media.Imaging;

namespace EveConsole.Mobile;

/// <summary>Characters' portraits, straight from EVE's image server, kept while the app runs.</summary>
internal static class Portraits
{
    private static readonly HttpClient Http = new() { BaseAddress = new("https://images.evetech.net/"), Timeout = TimeSpan.FromSeconds(20) };
    private static readonly Dictionary<long, Task<Bitmap?>> Known = [];

    /// <summary>For the check of these screens, which asks nobody on the internet anything.</summary>
    internal static bool Off { get; set; }

    /// <summary>From the screen's thread. Null where there is none to be had: it is decoration, and asked for again next time.</summary>
    public static async Task<Bitmap?> OfAsync(long character)
    {
        if (Off) return null;
        if (!Known.TryGetValue(character, out var portrait)) Known[character] = portrait = LoadAsync(character);
        var picture = await portrait;
        if (picture is null) Known.Remove(character);
        return picture;
    }

    private static async Task<Bitmap?> LoadAsync(long character)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(new Uri($"characters/{character}/portrait?size=128", UriKind.Relative)).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or ArgumentException) { return null; }
    }
}
