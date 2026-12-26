using Avalonia.Media.Imaging;

namespace EveConsole.Services;

/// <summary>People's pictures decoded for drawing, each once. Kept by what is in them, so a changed picture is another one.</summary>
public static class AvatarImages
{
    private const int ShownSize = 96;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, Bitmap?> Images = [];
    private static readonly HashSet<string> Loading = [];

    /// <summary>The picture to draw for someone, or null for an initial: none known, or not read yet, in which case
    /// <see cref="AvatarService.Changed"/> says when it is.</summary>
    public static Bitmap? For(AvatarService service, AvatarRef who)
    {
        if (who.Service == Messages.EveChatDmSource.Name) return Portrait(service, who.Person);
        if (service.HashOf(who) is not { } hash) return null;
        lock (Gate)
        {
            if (Images.TryGetValue(hash, out var image)) return image;
            if (!Loading.Add(hash)) return null;
        }
        _ = LoadAsync(service, hash);
        return null;
    }

    /// <summary>On EVEChat everybody is a character, whose portrait the game's image server has.</summary>
    private static Bitmap? Portrait(AvatarService service, string character)
    {
        var url = $"https://images.evetech.net/characters/{character}/portrait?size=64";
        lock (Gate)
        {
            if (Images.TryGetValue(url, out var image)) return image;
            if (!Loading.Add(url)) return null;
        }
        _ = FetchAsync();
        return null;

        async Task FetchAsync()
        {
            var image = await EveImageCache.GetAsync(url);
            lock (Gate) { Images[url] = image; Loading.Remove(url); }
            if (image is not null) service.Tell();
        }
    }

    private static async Task LoadAsync(AvatarService service, string hash)
    {
        Bitmap? image = null;
        try
        {
            if (await service.BytesAsync(hash) is { Length: > 0 } bytes)
                image = await Task.Run(() =>
                {
                    using var stream = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(stream, ShownSize, BitmapInterpolationMode.HighQuality);
                });
        }
        catch (Exception e)
        {
            service.ShowFailed(e);
        }

        lock (Gate)
        {
            Images[hash] = image;
            Loading.Remove(hash);
        }
        if (image is not null) service.Tell();
    }
}
