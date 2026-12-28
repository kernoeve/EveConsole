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
    /// <summary>What it is under in the PC's own menu.</summary>
    string Heading { get; }
    /// <summary>A shorter name for the bottom of the screen, where the whole of it has no room.</summary>
    string? Short => null;

    Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct);

    /// <summary>Does what one of its actions says. Throws <see cref="GoneException"/> when what it was about is not there any more, or never was.</summary>
    Task<ActReply> ActAsync(ActRequest act, CancellationToken ct) => throw new GoneException();

    /// <summary>One of the pictures in its rows, or null when it cannot be had.</summary>
    /// <param name="of">As <see cref="ScreenImage.Of"/> has it. ⚠️ From the phone: it may be anything.</param>
    Task<byte[]?> ImageAsync(string of, CancellationToken ct) => Task.FromResult<byte[]?>(null);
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
    public static ScreenReply Listed<T>(ScreenReply screen, IEnumerable<T> all, Func<T, ScreenRow> row, string title = "")
    {
        var list = all as IReadOnlyCollection<T> ?? [.. all];
        if (list.Count == 0 && screen.Empty is not null) return screen with { Sections = [] };
        return screen with
        {
            Sections = [.. screen.Sections, new(title, [.. list.Take(MostRows).Select(row)])],
            Note     = Lines(screen.Note, list.Count > MostRows ? string.Format(PhoneText.OnlyFirst, MostRows, list.Count) : null),
        };
    }

    // ── How far back ─────────────────────────────────────────────────────────

    public const string MonthId = "30";
    /// <summary>For a screen whose choices are how far back it looks. A month where nothing is asked for.</summary>
    public static IReadOnlyList<ScreenChoice> Periods => [new("7", FinanceText.Last7Days), new(MonthId, FinanceText.Last30Days), new("90", FinanceText.Last90Days), new("365", FinanceText.Last365Days)];
    public static int Days(string? show) => show switch { "7" => 7, "90" => 90, "365" => 365, _ => 30 };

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
    public static string Alliance(long id)    => $"alliances/{id}/logo";
    public static string Owner(long id, bool corporation) => corporation ? Corporation(id) : Portrait(id);
}

/// <summary>Something that takes the PC a while to put together: made once for everybody who looks within its time.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "Lives as long as the screen it belongs to, which is until the process exits.")]
internal sealed class Kept<T>(TimeSpan life) where T : class
{
    private readonly SemaphoreSlim _one = new(1, 1);
    private (T Value, DateTimeOffset At)? _last;

    /// <param name="fresh">Asked for by hand; one made only just now will do all the same.</param>
    public async Task<(T Value, DateTimeOffset At)> GetAsync(Func<CancellationToken, Task<T>> make, bool fresh, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_last is { } last && AppClock.UtcNow - last.At < (fresh ? TimeSpan.FromSeconds(5) : life)) return last;
            var made = (await make(ct).ConfigureAwait(false), AppClock.UtcNow);
            _last = made;
            return made;
        }
        finally { _one.Release(); }
    }
}
