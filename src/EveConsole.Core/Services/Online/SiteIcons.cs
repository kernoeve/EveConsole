using System.Net;
using System.Text.RegularExpressions;

namespace EveConsole.Services.Online;

/// <summary>Finds the icon a site shows in a browser's tab, for the links listed here that go to it.</summary>
/// <remarks>⚠️ Read once, by the app of whoever added the link, and kept with it: opening the list asks the sites in it nothing.</remarks>
public static partial class SiteIcons
{
    private const long MostPageBytes = 6_000_000;
    private const long MostIconBytes = 500_000;
    private const int  WantedSide    = 32;

    /// <summary>Where what went wrong is written: nobody waits for an icon, so nobody would see it.</summary>
    public static AppErrorLogger? Errors { get; set; }

    /// <summary>Test seam: how something is fetched.</summary>
    public static Func<string, long, CancellationToken, Task<byte[]?>> Fetch { get; set; } = (url, most, ct) => WebPictures.FetchAsync(url, ct, most);

    /// <summary>The first of the site's icons that <paramref name="read"/> makes something of, or null.</summary>
    public static async Task<string?> FindAsync(Uri page, Func<byte[], string?> read, CancellationToken ct = default)
    {
        var html = await Fetch(page.AbsoluteUri, MostPageBytes, ct) is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes) : "";
        foreach (var address in Named(html, page).Take(4).Append(new Uri(page, "/favicon.ico")))
        {
            if (await Fetch(address.AbsoluteUri, MostIconBytes, ct) is not { } icon) continue;
            try
            {
                if (read(icon) is { } made) return made;
            }
            catch (Exception ex)
            {
                // A damaged picture: the site may have another.
                Errors?.Log(nameof(SiteIcons), address.AbsoluteUri, ex);
            }
        }
        return null;
    }

    /// <summary>The icons a page names, best first: the smallest that is big enough, then the biggest of the rest.</summary>
    public static IReadOnlyList<Uri> Named(string html, Uri page)
    {
        List<(Uri Address, int Side, bool Touch)> found = [];
        foreach (Match tag in LinkTag().Matches(html))
        {
            var parts = Attribute().Matches(tag.Value).GroupBy(a => a.Groups["name"].Value.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups["value"].Value).Trim('"', '\'', ' '));
            var rel   = parts.GetValueOrDefault("rel", "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var touch = rel.Contains("apple-touch-icon");
            if (!touch && !rel.Contains("icon")) continue;
            // A drawing, which cannot be read here.
            var href = parts.GetValueOrDefault("href", "");
            if (parts.GetValueOrDefault("type", "").Contains("svg", StringComparison.OrdinalIgnoreCase) || href.Contains(".svg", StringComparison.OrdinalIgnoreCase)) continue;
            if (href.Length == 0 || !Uri.TryCreate(page, href, out var address) || address.Scheme is not ("http" or "https")) continue;
            _ = int.TryParse(parts.GetValueOrDefault("sizes", "").Split('x', 'X')[0], out var side);
            found.Add((address, side, touch));
        }
        return [.. found.OrderBy(f => f.Touch).ThenBy(f => f.Side >= WantedSide ? 0 : 1).ThenBy(f => f.Side >= WantedSide ? f.Side : -f.Side).Select(f => f.Address).Distinct()];
    }

    [GeneratedRegex("<link\\b[^>]*>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex LinkTag();

    [GeneratedRegex("(?<name>[a-z-]+)\\s*=\\s*(?<value>\"[^\"]*\"|'[^']*'|[^\\s>]+)", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Attribute();
}
