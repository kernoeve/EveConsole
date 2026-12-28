using System.Globalization;
using System.Text.Json;
using Avalonia.Media.Imaging;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Mobile;

/// <summary>One line of a <see cref="PageViewModel"/>'s list.</summary>
public interface IItem
{
    /// <summary>What it was made of: the same again is left as it is.</summary>
    string Signature { get; }
}

public sealed record HeadingVm(string Text) : IItem { public string Signature => "h" + Text; }
public sealed record TextVm(string Text) : IItem    { public string Signature => "t" + Text; }
public sealed class FiguresVm(string signature, IReadOnlyList<FigureVm> all) : IItem
{
    public string Signature => signature;
    public IReadOnlyList<FigureVm> All => all;
}

public sealed record FactVm(string Name, string Value);
/// <summary>Names and values in one card.</summary>
public sealed class FactsVm(string signature, IReadOnlyList<FactVm> all) : IItem
{
    public string Signature => signature;
    public IReadOnlyList<FactVm> All => all;
}

public sealed record ButtonVm(string Name, Tap Do);
public sealed class ButtonsVm(string signature, IReadOnlyList<ButtonVm> all) : IItem
{
    public string Signature => signature;
    public IReadOnlyList<ButtonVm> All => all;
}

/// <summary>Something said in a conversation.</summary>
public sealed class TalkVm : Observable, IItem
{
    public TalkVm(string signature, ScreenRow row, PageViewModel page)
    {
        (Signature, _row) = (signature, row);
        Open = new(() => page.Open(row));
        if (row.Picture is { } path) _ = LoadAsync(path);
        Images = [.. (row.Images ?? []).Select(i => new ImageVm(i, page))];
    }

    private readonly ScreenRow _row;
    public string Signature { get; }
    public IReadOnlyList<ImageVm> Images { get; }
    public bool   HasImages => Images.Count > 0;
    public string Who    => _row.Title;
    public string Text   => _row.Text ?? "";
    public bool   HasText => Text.Length > 0;
    public string When   => _row.Under ?? "";
    /// <summary>What goes with it: its reactions, how many answered.</summary>
    public string After  => _row.Value ?? "";
    /// <summary>Said, and not the way to what it opens.</summary>
    public bool   HasPlainAfter => After.Length > 0 && !CanOpen;
    public bool   IsMine => _row.Tone == "mine";
    public bool   IsWarn => _row.Tone == "warn";
    public bool   IsBad  => _row.Tone == "bad";
    public bool   HasWho => Who.Length > 0;
    public bool   CanOpen => _row.Opens is not null;
    public Tap    Open { get; }

    private Bitmap? _picture;
    public Bitmap? Picture { get => _picture; private set { if (Set(ref _picture, value)) Changed(nameof(HasPicture)); } }
    public bool HasPicture => _picture is not null;
    private async Task LoadAsync(string path) => Picture = await Pictures.OfAsync(path);
}

/// <summary>A row, and what it opens into.</summary>
public sealed class RowVm : Observable, IItem
{
    private readonly ScreenRow _row;

    public RowVm(string signature, ScreenRow row, PageViewModel page)
    {
        (Signature, _row) = (signature, row);
        Open = new(() => page.Open(row));
        if (row.Actions?.FirstOrDefault(a => a.Quick) is { } quick && row.Id is { } on)
        {
            Quick     = new(() => page.ActAsync(on, quick));
            QuickName = quick.Name;
        }
        CountDown();
        if (row.Picture is { } path) _ = LoadAsync(path);
    }

    public string Signature { get; }
    public ScreenRow Row => _row;
    public string  Title => _row.Title;
    public string? Text  => _row.Text;
    public string? Under => _row.Under;
    public bool HasText  => _row.Text is { Length: > 0 };
    public bool HasUnder => _row.Under is { Length: > 0 };
    public bool HasSide  => HasUnder || HasValue;

    public bool IsGood => _row.Tone == "good";
    public bool IsWarn => _row.Tone == "warn";
    public bool IsBad  => _row.Tone == "bad";
    public double Strength => _row.Tone == "dim" ? 0.55 : 1;

    public bool CanOpen => _row.Opens is not null || _row.More is { Count: > 0 } || _row.Actions?.Any(a => !a.Quick) == true;
    public Tap  Open  { get; }
    public Tap? Quick { get; }
    public string QuickName { get; } = "";
    public bool HasQuick => Quick is not null;

    // ── What counts down ─────────────────────────────────────────────────────

    private string? _value;
    public string? Value { get => _value; private set { if (Set(ref _value, value)) { Changed(nameof(HasValue)); Changed(nameof(HasSide)); } } }
    public bool HasValue => _value is { Length: > 0 };

    private double _done;
    /// <summary>Of what is running, how much of its time is over; from 0 to 1.</summary>
    public double Done { get => _done; private set => Set(ref _done, value); }
    public bool HasDone => _row is { From: not null, Until: not null };

    public void CountDown()
    {
        if (_row.Until is not { } until) { Value = _row.Value; return; }
        var now  = AppClock.UtcNow;
        var left = until - now;
        Value = left > TimeSpan.Zero ? Left(left) : _row.Passed ?? _row.Value ?? "";
        if (_row.From is { } from && until > from) Done = Math.Clamp((now - from) / (until - from), 0, 1);
    }

    private static string Left(TimeSpan t) =>
        t.TotalDays >= 1  ? string.Format(MobileText.SpanDays, (int)t.TotalDays, t.Hours)
      : t.TotalHours >= 1 ? string.Format(MobileText.SpanHours, (int)t.TotalHours, t.Minutes)
                          : string.Format(MobileText.SpanMinutes, (int)t.TotalMinutes, t.Seconds);

    private Bitmap? _picture;
    public Bitmap? Picture { get => _picture; private set => Set(ref _picture, value); }
    /// <summary>There is room for one, before it is there: the words do not move when it comes.</summary>
    public bool HasPicture => _row.Picture is not null;
    private async Task LoadAsync(string path) => Picture = await Pictures.OfAsync(path);
}

/// <summary>The PC's sections as lines of one list.</summary>
internal static class ItemMaker
{
    public static List<(string Signature, Func<IItem> Make)> Of(IEnumerable<ScreenSection> sections, PageViewModel page)
    {
        var made = new List<(string, Func<IItem>)>();
        foreach (var s in sections)
        {
            if (s.Title.Length > 0) { var heading = new HeadingVm(s.Title); made.Add((heading.Signature, () => heading)); }
            if (s.Chart is { Times.Count: > 1, Lines.Count: > 0 } chart)
            {
                var sign = "c" + JsonSerializer.Serialize(new ScreenReply(default, [new("", [], Chart: chart)]), CompanionJson.Default.ScreenReply);
                made.Add((sign, () => new ChartVm(sign, chart)));
            }
            switch (s.Look)
            {
                case "figures" when s.Rows.Count > 0:
                    One("f", s.Rows, sign => new FiguresVm(sign, [.. s.Rows.Select(r => new FigureVm(r.Title, r.Value ?? "", r.Under ?? ""))]));
                    break;
                case "facts" when s.Rows.Count > 0:
                    One("n", s.Rows, sign => new FactsVm(sign, [.. s.Rows.Select(r => new FactVm(r.Title, r.Value ?? r.Text ?? ""))]));
                    break;
                case "text":
                    foreach (var r in s.Rows) { var text = new TextVm(r.Title); made.Add((text.Signature, () => text)); }
                    break;
                default:
                    foreach (var r in s.Rows)
                    {
                        var sign = Written([r]);
                        if (s.Look == "talk") made.Add(("s" + sign, () => new TalkVm("s" + sign, r, page)));
                        else made.Add(("r" + sign, () => new RowVm("r" + sign, r, page)));
                    }
                    break;
            }
            if (s is { Id: { } on, Actions: { Count: > 0 } actions })
                made.Add(($"b{on}{string.Concat(actions.Select(a => a.Id + a.Name))}", () => Buttons(on, actions, page)));

            void One(string kind, IReadOnlyList<ScreenRow> rows, Func<string, IItem> make)
            {
                var sign = kind + Written(rows);
                made.Add((sign, () => make(sign)));
            }
        }
        return made;
    }

    public static ButtonsVm Buttons(string on, IEnumerable<RowAction> actions, PageViewModel page)
    {
        var all = actions.Where(a => !a.Quick).ToList();
        return new($"b{on}{string.Concat(all.Select(a => a.Id + a.Name))}", [.. all.Select(a => new ButtonVm(a.Name, new(() => page.ActAsync(on, a))))]);
    }

    private static string Written(IReadOnlyList<ScreenRow> rows) => JsonSerializer.Serialize(new ScreenReply(default, [new("", rows)]), CompanionJson.Default.ScreenReply);

    /// <summary>The rows with these words in them, in any order, and nothing of the sections without any.</summary>
    public static IEnumerable<ScreenSection> With(IEnumerable<ScreenSection> sections, string find)
    {
        var words = find.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return sections;
        var how = CultureInfo.CurrentCulture.CompareInfo;
        bool Has(string? text, string word) => text is not null && how.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        return sections.Where(s => s.Look is null).Select(s => s with { Rows = [.. s.Rows.Where(r => Array.TrueForAll(words, w => Has(r.Title, w) || Has(r.Text, w) || Has(r.Value, w) || Has(r.Under, w)))] })
                       .Where(s => s.Rows.Count > 0);
    }
}
