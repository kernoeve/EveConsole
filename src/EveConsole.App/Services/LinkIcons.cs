using Avalonia.Media.Imaging;
using EveConsole.Services.Online;
using SkiaSharp;

namespace EveConsole.Services;

/// <summary>The site icons links are listed with: made small, given to a link, and drawn.</summary>
public static class LinkIcons
{
    private const int Side = 32;

    private static readonly Dictionary<string, Bitmap?> Drawn = [];
    private static readonly HashSet<string> Tried = [];
    private static readonly Lock Gate = new();

    /// <summary>The picture, or null when there is none or it is not one. Each site's is read once.</summary>
    public static Bitmap? Picture(string? icon)
    {
        if (string.IsNullOrEmpty(icon)) return null;
        lock (Gate)
        {
            if (Drawn.TryGetValue(icon, out var known)) return known;
            Bitmap? picture = null;
            try
            {
                using var bytes = new MemoryStream(Convert.FromBase64String(icon));
                picture = new Bitmap(bytes);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException) { picture = null; }   // The server's word for it only: drawn as a link without one.
            return Drawn[icon] = picture;
        }
    }

    /// <summary>Any picture a site has for an icon, as the small PNG that is kept. Null when it is not one that can be read.</summary>
    public static string? Small(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info is not { Width: > 0 and <= 2048, Height: > 0 and <= 2048 }) return null;
        using var whole = SKBitmap.Decode(codec);
        if (whole is null) return null;
        // Fitted in, so one that is not square keeps its shape.
        var scale = Math.Min((float)Side / whole.Width, (float)Side / whole.Height);
        var (width, height) = (whole.Width * scale, whole.Height * scale);
        using var small = new SKBitmap(new SKImageInfo(Side, Side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(small))
        using (var picture = SKImage.FromBitmap(whole))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(picture, SKRect.Create((Side - width) / 2, (Side - height) / 2, width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var png = small.Encode(SKEncodedImageFormat.Png, 100);
        return png is { Size: > 0 } ? Convert.ToBase64String(png.AsSpan()) : null;
    }

    /// <summary>
    /// Gives a link the icon of its site, when the site has one. Once for each address while the app
    /// runs: a site without an icon, or a server without them, is not asked again each time. Nobody
    /// waits for it, so it does not throw.
    /// </summary>
    public static async Task GiveAsync(ServerConnection on, string id, string? url)
    {
        if (WebPages.AddressOf(url) is not { } page) return;
        lock (Gate) if (!Tried.Add($"{on.Server.Address} {id} {url}")) return;
        try
        {
            if (await Task.Run(() => SiteIcons.FindAsync(page, Small)) is { } icon) await on.Community.SetIconAsync(id, icon);
        }
        catch (Exception ex)
        {
            SiteIcons.Errors?.Log(nameof(LinkIcons), page.AbsoluteUri, ex);
        }
    }
}
