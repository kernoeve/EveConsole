using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>One screen of the phone app, put together from what the desktop's own screens read. See <see cref="ScreenReply"/>.</summary>
public interface ICompanionScreen
{
    /// <summary>Kept: a phone remembers what it last showed by it.</summary>
    string Id   { get; }
    /// <summary>As the PC's own menu has it.</summary>
    string Name { get; }
    string Icon { get; }
    /// <summary>A shorter name for the bottom of the screen, where the whole of it has no room.</summary>
    string? Short => null;

    Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct);

    /// <summary>Does what one of its actions says. Throws <see cref="GoneException"/> when what it was about is not there any more, or never was.</summary>
    Task<ActReply> ActAsync(ActRequest act, CancellationToken ct) => throw new GoneException();
}

/// <summary>What was asked for is not there any more.</summary>
public sealed class GoneException : Exception;

/// <summary>What the screens have in common.</summary>
internal static class Say
{
    /// <summary>A moment, as the PC's own lists write it.</summary>
    public static string When(DateTimeOffset at) => at.ToLocalTime().ToString(CommonText.DateDayTime);

    /// <summary>What there is of it, with a dot between.</summary>
    public static string Dots(params IEnumerable<string?> parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
    /// <summary>What there is of it, a line each; null for nothing.</summary>
    public static string? Lines(params IEnumerable<string?> parts) => string.Join('\n', parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : null;

    /// <summary>A name with how many there are of it.</summary>
    public static string Count(string name, int count) => $"{name} ({count:N0})";

    /// <summary>So many rows a phone is sent of one list: more is nothing to scroll through, and what is typed to find one looks no further.</summary>
    private const int MostRows = 400;

    /// <summary>The screen with these under what it has, the first of them where there are too many, and saying so.</summary>
    public static ScreenReply Listed<T>(ScreenReply screen, IEnumerable<T> all, Func<T, ScreenRow> row)
    {
        var list = all as IReadOnlyCollection<T> ?? [.. all];
        if (list.Count == 0 && screen.Empty is not null) return screen with { Sections = [] };
        return screen with
        {
            Sections = [.. screen.Sections, new("", [.. list.Take(MostRows).Select(row)])],
            Note     = Lines(screen.Note, list.Count > MostRows ? string.Format(PhoneText.OnlyFirst, MostRows, list.Count) : null),
        };
    }

    public static string? Volume(double m3) => m3 switch { <= 0 => null, < 10 => $"{m3:N1} m³", _ => $"{m3:N0} m³" };

    /// <summary>Names and values, the ones with nothing to say left out.</summary>
    public static ScreenSection Facts(string title, params (string Name, string? Value)[] facts) =>
        new(title, [.. facts.Where(f => !string.IsNullOrEmpty(f.Value)).Select(f => new ScreenRow(f.Name, Value: f.Value))], "facts");

    public static ScreenSection Text(string title, params IEnumerable<string?> paragraphs) =>
        new(title, [.. paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => new ScreenRow(p!))], "text");

    /// <summary>Those of them with anything in them.</summary>
    public static IReadOnlyList<ScreenSection> Filled(params IEnumerable<ScreenSection?> sections) =>
        [.. sections.Where(s => s is not null && (s.Rows.Count > 0 || s.Chart is not null || s.Actions is { Count: > 0 })).Select(s => s!)];

    /// <summary>A blueprint has no icon, and the image server refuses one.</summary>
    public static string Type(long id, PrintKind print = PrintKind.None) => $"types/{id}/{(print == PrintKind.None ? "icon" : PrintLabel.Picture(print))}";
    public static string Portrait(long id)    => $"characters/{id}/portrait";
    public static string Corporation(long id) => $"corporations/{id}/logo";
    public static string Owner(long id, bool corporation) => corporation ? Corporation(id) : Portrait(id);
}
