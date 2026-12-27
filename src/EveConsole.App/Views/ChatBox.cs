using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>What the start of a line can make of it.</summary>
public enum ChatLineKind { Bullets, Numbers, Quote, Checks }

/// <summary>
/// A box a message is written in as it will look: bold is bold there, and nobody sees a sign of Markdown,
/// which is only what <see cref="Value"/> holds. Where a service shows only plain text, so does this.
///
/// <para>⚠️ A text box under it all, so that writing, selecting and languages that compose their letters work as
/// everywhere. What it lacks is looks: each change of its text is found out by comparing, and the looks follow.</para>
/// </summary>
public sealed partial class ChatBox : TextBox
{
    public static readonly StyledProperty<string> ValueProperty = AvaloniaProperty.Register<ChatBox, string>(nameof(Value), "", defaultBindingMode: BindingMode.TwoWay, coerce: (_, v) => v ?? "");
    public static readonly StyledProperty<bool> FormatsProperty = AvaloniaProperty.Register<ChatBox, bool>(nameof(Formats));

    public static readonly StyledProperty<bool> IsArticleProperty = AvaloniaProperty.Register<ChatBox, bool>(nameof(IsArticle));

    private const int MostUndone = 200;
    private readonly record struct State(ChatRich Rich, int Caret);

    private readonly List<State> _undo = [], _redo = [];
    private List<ChatMark> _marks = [];
    private ChatStyle? _next;
    private bool _setting, _typing, _telling;
    private int _typedTo = -1;

    public ChatBox()
    {
        AcceptsReturn = true;
        NewLine       = "\n";
        IsUndoEnabled = false;   // Its own knows only words.
        TextWrapping  = TextWrapping.Wrap;
    }

    protected override Type StyleKeyOverride => typeof(ChatBox);

    /// <summary>What is written, as it is sent: Markdown where it <see cref="Formats"/>, else the words.</summary>
    public string Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>Whether what is written here can be formatted.</summary>
    public bool Formats { get => GetValue(FormatsProperty); set => SetValue(FormatsProperty, value); }

    /// <summary>Whether an article is written here: it has a few more styles than a message, and Enter only ever starts a new line.</summary>
    public bool IsArticle { get => GetValue(IsArticleProperty); set => SetValue(IsArticleProperty, value); }

    /// <summary>Whether it is a cell of a table: words and their looks, without lists, headings or anything else that is a line's.</summary>
    public bool IsCell { get; init; }

    /// <summary>Turns <c>:tada:</c> into what it stands for. Not where a server has emotes of its own, which are written so too.</summary>
    public bool WritesEmojis { get; set; } = true;

    /// <summary>Enter was pressed, which sends. With Shift or Alt it is a new line, and on its own too for whoever chose so: see <see cref="EnterKey"/>.</summary>
    public event Action? Submitted;

    /// <summary>A link is wanted for what is selected.</summary>
    public event Action? LinkWanted;

    /// <summary>A table is wanted, or the one the caret is in is to be changed.</summary>
    public event Action? TableWanted;

    /// <summary>What the caret is in may be another style than before.</summary>
    public event Action? LooksChanged;

    internal IReadOnlyList<ChatMark> Marks => _marks;
    internal ChatRich Rich => new(Text ?? "", _marks);
    private string Said => Text ?? "";
    private (int From, int To) Selected => (Math.Clamp(Math.Min(SelectionStart, SelectionEnd), 0, Said.Length), Math.Clamp(Math.Max(SelectionStart, SelectionEnd), 0, Said.Length));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty && !_telling) Load(change.GetNewValue<string>());
        else if (change.Property == FormatsProperty || change.Property == IsArticleProperty) { if (!_telling) Load(Value); }
        else if (change.Property == TextProperty && !_setting) Follow(change.GetOldValue<string?>() ?? "", Said);
        else if (change.Property == CaretIndexProperty || change.Property == SelectionStartProperty || change.Property == SelectionEndProperty)
        {
            // Bold chosen for what comes next is forgotten once the caret goes elsewhere.
            if (!_setting && !_typing && _next is not null && CaretIndex != _typedTo) _next = null;
            LooksChanged?.Invoke();
        }
    }

    /// <summary>Another message altogether.</summary>
    private void Load(string value)
    {
        _undo.Clear();
        _redo.Clear();
        _next = null;
        var rich = Formats ? ChatRich.FromMarkdown(value, IsArticle) : ChatRich.Plain(value);
        Show(rich, rich.Text.Length, tell: false);
    }

    /// <summary>Another text altogether, already with its looks.</summary>
    internal void Load(ChatRich rich)
    {
        _undo.Clear();
        _redo.Clear();
        _next = null;
        Show(rich, rich.Text.Length);
    }

    /// <summary>The text changed under the marks: those of what stayed stay, and what is new looks like what it was put into.</summary>
    private void Follow(string was, string now)
    {
        var hint = Math.Min(Selected.From, CaretIndex);
        var most = Math.Min(was.Length, now.Length);
        var from = 0;
        while (from < most && from < hint && was[from] == now[from]) from++;
        var same = 0;
        while (same < most - from && was[^(same + 1)] == now[^(same + 1)]) same++;
        var (gone, added) = (was.Length - same - from, now.Length - same - from);

        // Letters one after the other are undone together, a word at a time.
        var goesOn = gone == 0 && added == 1 && from == _typedTo && !char.IsWhiteSpace(now[from]);
        if (!goesOn) Remember(new State(new ChatRich(was, [.. _marks]), Math.Min(from + gone, was.Length)));
        _typedTo = gone == 0 ? from + added : -1;

        _marks.RemoveRange(from, gone);
        _marks.InsertRange(from, Enumerable.Range(from, added).Select(i => MarkFor(now[i], now, from)).ToList());
        Tell();
    }

    /// <param name="all">What is written, as far as where it is put.</param>
    private ChatMark MarkFor(char added, string all, int from)
    {
        var before = from > 0 ? _marks[from - 1] : default;
        var style  = _next ?? before.Style;
        if (_next is null && from > 0 && all[from - 1] == '\n' && !before.Has(ChatStyle.Whole)) style = ChatStyle.None;
        if ((style & ChatStyle.Whole) is not ChatStyle.None and var whole) return new ChatMark(whole);
        // Put before the first letter of a heading, it is one of the heading's.
        if (from < _marks.Count && (style & ChatStyle.Headings) == 0) style |= _marks[from].Style & ChatStyle.Headings;
        return added == '\n' ? default : new ChatMark(style, _next is null && from < _marks.Count && _marks[from].Url == before.Url ? before.Url : null);
    }

    private void Remember(State state)
    {
        _undo.Add(state);
        if (_undo.Count > MostUndone) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>A line is a heading as a whole or not at all, whatever was put into it or joined to it: what it begins with says.</summary>
    private void EvenHeadings()
    {
        for (var start = 0; start < _marks.Count; start = LineEnd(start) + 1)
        {
            var (end, first) = (LineEnd(start), start);
            while (Said.AsSpan(first, end - first).StartsWith(ChatRich.Quote)) first += ChatRich.Quote.Length;
            if (first == end) continue;
            var heading = _marks[first].Style & ChatStyle.Headings;
            for (var i = first; i < end; i++)
                if ((_marks[i].Style & ChatStyle.Headings) != heading) _marks[i] = _marks[i] with { Style = _marks[i].Style & ~ChatStyle.Headings | heading };
        }
    }

    private void Tell()
    {
        if (Formats) EvenHeadings();
        _telling = true;
        try { SetCurrentValue(ValueProperty, Formats ? Rich.ToMarkdown(IsArticle) : Said); }
        finally { _telling = false; }
        Redraw();
    }

    private void Show(ChatRich rich, int caret, bool tell = true, int? selectTo = null)
    {
        _setting = true;
        try
        {
            _marks = [.. rich.Marks];
            SetCurrentValue(TextProperty, rich.Text);
            SetCurrentValue(CaretIndexProperty, selectTo ?? caret);
            SetCurrentValue(SelectionStartProperty, caret);
            SetCurrentValue(SelectionEndProperty, selectTo ?? caret);
        }
        finally { _setting = false; }
        if (tell) Tell(); else Redraw();
        LooksChanged?.Invoke();
    }

    private void Redraw() => _presenter?.Redraw();

    private ChatTextPresenter? _presenter;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _presenter = e.NameScope.Find<ChatTextPresenter>("PART_TextPresenter");
        Redraw();
    }

    // ── Changes of its own ────────────────────────────────────────────────────

    private void Change(ChatRich rich, int caret, int? selectTo = null)
    {
        Remember(new State(Rich, CaretIndex));
        _typedTo = -1;
        Show(rich, caret, selectTo: selectTo);
    }

    private ChatRich With(int from, int to, string text, ChatMark mark)
    {
        var marks = _marks.ToList();
        marks.RemoveRange(from, to - from);
        marks.InsertRange(from, Enumerable.Repeat(mark, text.Length));
        return new ChatRich(Said[..from] + text + Said[to..], marks);
    }

    /// <summary>Puts text where the caret is, in place of what is selected.</summary>
    public void Insert(string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var (from, to) = Selected;
        Put(from, to, text);
    }

    /// <summary>Puts text in place of part of what is written.</summary>
    public void Put(int from, int to, string text)
    {
        if (text.Length == 0) return;
        var mark = MarkFor(text[0], Said, from);
        var rich = With(from, to, text, mark.Has(ChatStyle.Whole) || !text.Contains('\n') ? mark : default);
        Change(rich, from + text.Length);
        Focus();
    }

    public void UndoLast() => Swap(_undo, _redo);
    public void RedoLast() => Swap(_redo, _undo);

    private void Swap(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new State(Rich, CaretIndex));
        _typedTo = -1;
        _next    = null;
        Show(state.Rich, state.Caret);
    }

    // ── Formatting ────────────────────────────────────────────────────────────

    /// <summary>What the caret is in, or what all that is selected has.</summary>
    public ChatStyle StyleHere
    {
        get
        {
            var (from, to) = Selected;
            if (from == to) return _next ?? (from > 0 && from <= _marks.Count && (Said[from - 1] != '\n' || _marks[from - 1].Has(ChatStyle.Whole)) ? _marks[from - 1].Style : ChatStyle.None);
            var all = (ChatStyle)~0;
            for (var i = from; i < to && i < _marks.Count; i++) if (!char.IsWhiteSpace(Said[i])) all &= _marks[i].Style;
            return all == (ChatStyle)~0 ? ChatStyle.None : all;
        }
    }

    public ChatLineKind? KindHere
    {
        get
        {
            var line = Said[LineStart(Selected.From)..];
            if (line.StartsWith(ChatRich.Quote.TrimEnd(), StringComparison.Ordinal)) return ChatLineKind.Quote;
            return ChatRich.ItemStart().Match(line) is not { Success: true } item ? null
                : item.Groups[2].Value switch { "•" => ChatLineKind.Bullets, "☐" or "☑" => ChatLineKind.Checks, _ => ChatLineKind.Numbers };
        }
    }

    /// <summary>Which heading the caret is in, 1 to 4, or none.</summary>
    public int HeadingHere
    {
        get
        {
            var start = LineStart(Selected.From);
            var first = start + LeadAt(Said, start);
            return ChatRich.Level(first < LineEnd(start) ? _marks[first].Style : _next ?? ChatStyle.None);
        }
    }

    /// <summary>Bold, italics, underlined, struck out or code: for what is selected, else for what is written next.</summary>
    public void Toggle(ChatStyle style)
    {
        if (!Formats) return;
        if (style == ChatStyle.Block) { ToggleBlock(); return; }
        var (from, to) = Selected;
        var had = StyleHere.HasFlag(style);
        // Over the line or under it, not both.
        var other = style switch { ChatStyle.Raised => ChatStyle.Lowered, ChatStyle.Lowered => ChatStyle.Raised, _ => ChatStyle.None };
        if (from == to) { if ((StyleHere & ChatStyle.Whole) == 0) { _next = (StyleHere ^ style) & ~other; _typedTo = CaretIndex; LooksChanged?.Invoke(); } Focus(); return; }

        var marks = _marks.ToList();
        for (var i = from; i < to; i++)
            if (!marks[i].Has(ChatStyle.Whole) && Said[i] != '\n') marks[i] = marks[i] with { Style = had ? marks[i].Style & ~style : (marks[i].Style | style) & ~other };
        Change(new ChatRich(Said, marks), from, to);
        Focus();
    }

    private void ToggleBlock()
    {
        var (from, to) = Selected;
        var (start, end) = (LineStart(from), LineEnd(to));
        var had   = StyleHere.HasFlag(ChatStyle.Block);
        var marks = _marks.ToList();
        for (var i = start; i < Math.Min(end + 1, marks.Count); i++) marks[i] = had ? default : new ChatMark(ChatStyle.Block);
        if (start == end) { _next = had ? ChatStyle.None : ChatStyle.Block; _typedTo = CaretIndex; }
        Change(new ChatRich(Said, marks), from, to);
        Focus();
    }

    /// <summary>Makes the lines selected a list or a quote, or plain again.</summary>
    public void Toggle(ChatLineKind kind)
    {
        if (!Formats || IsCell) return;
        var (from, to) = Selected;
        var had    = KindHere == kind;
        var starts = LineStarts(from, to);

        var rich   = Rich;
        var number = starts.Count;
        foreach (var at in Enumerable.Reverse(starts))
        {
            var was = LeadAt(rich.Text, at);
            var now = had ? "" : kind switch { ChatLineKind.Bullets => ChatRich.Bullet, ChatLineKind.Quote => ChatRich.Quote, ChatLineKind.Checks => ChatRich.Undone, _ => $"{number.ToString(CultureInfo.InvariantCulture)}. " };
            number--;
            var marks = rich.Marks.ToList();
            marks.RemoveRange(at, was);
            marks.InsertRange(at, new ChatMark[now.Length]);
            rich = new ChatRich(rich.Text[..at] + now + rich.Text[(at + was)..], marks);
            if (kind != ChatLineKind.Quote)   // An item is no heading.
                for (var i = at; i < marks.Count && rich.Text[i] != '\n'; i++) marks[i] = marks[i] with { Style = marks[i].Style & ~ChatStyle.Headings };
            if (at <= from) from = Math.Max(at, from + now.Length - was);
            to = Math.Max(at, to + now.Length - was);
        }
        Change(rich, from, to);
        Focus();
    }

    private List<int> LineStarts(int from, int to)
    {
        var starts = new List<int> { LineStart(from) };
        for (var i = starts[0]; i < to; i++) if (Said[i] == '\n' && i + 1 <= to) starts.Add(i + 1);
        return starts;
    }

    /// <summary>Makes the lines selected headings, 1 to 4, or words again.</summary>
    public void SetHeading(int level)
    {
        if (!Formats || IsCell) return;
        var (from, to) = Selected;
        var heading = ChatRich.Heading(level);
        var rich    = Rich;
        var empty   = from == to && LineStart(from) + LeadAt(Said, LineStart(from)) == LineEnd(from);
        foreach (var at in Enumerable.Reverse(LineStarts(from, to)))
        {
            var end = rich.Text.IndexOf('\n', at) is var found and >= 0 ? found : rich.Text.Length;
            if (rich.Text[at..end] == ChatRich.Rule) continue;
            // In a quote it stays there; an item is one no more.
            var was   = level > 0 && !rich.Text.AsSpan(at).StartsWith(ChatRich.Quote) ? LeadAt(rich.Text, at) : 0;
            var marks = rich.Marks.ToList();
            for (var i = at; i < Math.Min(end + 1, marks.Count); i++) marks[i] = marks[i] with { Style = marks[i].Style & ~(ChatStyle.Headings | ChatStyle.Whole) | (i < end ? heading : ChatStyle.None) };
            marks.RemoveRange(at, was);
            rich = new ChatRich(rich.Text[..at] + rich.Text[(at + was)..], marks);
            if (at <= from) from = Math.Max(at, from - was);
            to = Math.Max(at, to - was);
        }
        Change(rich, from, to);
        if (empty) (_next, _typedTo) = (heading, CaretIndex);
        LooksChanged?.Invoke();
        Focus();
    }

    /// <summary>A line across, under the one the caret is in.</summary>
    public void InsertRule()
    {
        if (!Formats || IsCell) return;
        var at = LineEnd(Selected.To);
        PutLines(at, ChatRich.Rule, default);
        Focus();
    }

    /// <summary>Asks for the table the caret is in to be changed, or for a new one.</summary>
    public void WantTable() { if (Formats && !IsCell) TableWanted?.Invoke(); }

    /// <summary>The lines of the table the caret is in.</summary>
    internal (int From, int To)? TableHere
    {
        get
        {
            var (start, end) = (LineStart(Selected.From), LineEnd(Selected.From));
            if (start == end || !_marks[start].Has(ChatStyle.Raw)) return null;
            while (start > 0 && _marks[LineStart(start - 1)].Has(ChatStyle.Raw)) start = LineStart(start - 1);
            while (end + 1 < Said.Length && _marks[end + 1].Has(ChatStyle.Raw)) end = LineEnd(end + 1);
            return (start, end);
        }
    }

    /// <summary>Puts a new table under the line the caret is in. Returns where it begins.</summary>
    internal int InsertTable(string table) => PutLines(LineEnd(Selected.To), table, new ChatMark(ChatStyle.Raw));

    /// <summary>Puts a table in place of the lines it was.</summary>
    /// <param name="anew">Whether this is the first change of several, which are undone as one.</param>
    internal void PutTable(int from, int to, string table, bool anew)
    {
        if (anew) Remember(new State(Rich, CaretIndex));
        _typedTo = -1;
        Show(With(from, to, table, new ChatMark(ChatStyle.Raw)), from + table.Length);
    }

    /// <summary>Takes a table's lines away.</summary>
    internal void RemoveTable(int from, int to)
    {
        if (to < Said.Length) to++;
        else if (from > 0) from--;
        Change(With(from, to, "", default), from);
    }

    /// <summary>Goes to the line after one, and makes it when there is none.</summary>
    internal void GoAfter(int line)
    {
        var end = LineEnd(Math.Min(line, Said.Length));
        if (end == Said.Length) Change(With(end, end, "\n", default), end + 1);
        else { SetCurrentValue(SelectionStartProperty, end + 1); SetCurrentValue(SelectionEndProperty, end + 1); SetCurrentValue(CaretIndexProperty, end + 1); }
        Focus();
    }

    /// <summary>Lines of their own after the one that ends there, or in place of it when it is empty, with a line to go on in. Returns where they begin.</summary>
    private int PutLines(int end, string text, ChatMark mark)
    {
        var before = LineStart(end) == end ? "" : "\n";
        var after  = end == Said.Length ? "\n" : "";
        var rich   = With(end, end, before + text + after, mark);
        var marks  = rich.Marks.ToList();
        var first  = end + before.Length;
        if (before.Length > 0) marks[end] = end > 0 && _marks[end - 1].Has(ChatStyle.Whole) ? new ChatMark(_marks[end - 1].Style & ChatStyle.Whole) : default;
        if (after.Length > 0) marks[first + text.Length] = default;
        Change(rich with { Marks = marks }, first + text.Length + 1);
        return first;
    }

    /// <summary>Puts what was copied in place of what is selected. An address over words makes a link of them, as people expect it to.</summary>
    public void PutCopied(string text)
    {
        var (from, to) = Selected;
        if (Formats && from < to && text.Trim() is var url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && ChatComposer.AddressOf(url) is { } address
            && Said[from..to] is var words && !words.Contains('\n')) SetLink(from, to, words, address);
        else Insert(text);
    }

    /// <summary>The link the caret is in, or what is selected would be one of.</summary>
    public (int From, int To, string Url) LinkHere
    {
        get
        {
            var (from, to) = Selected;
            var at = from < to ? from : from - 1;
            if (at < 0 || at >= _marks.Count || _marks[at].Url is not { } url) return (from, to, "");
            while (from > 0 && _marks[from - 1].Url == url) from--;
            while (to < _marks.Count && _marks[to].Url == url) to++;
            return (from, to, url);
        }
    }

    /// <summary>Makes part of what is written a link, with those words. Without an address it is one no more.</summary>
    public void SetLink(int from, int to, string words, string url)
    {
        if (words.Length == 0) words = url;
        if (words.Length == 0) return;
        var style = from < _marks.Count && from < to ? _marks[from].Style & ~ChatStyle.Whole : ChatStyle.None;
        Change(With(from, to, words, new ChatMark(style, url.Length == 0 ? null : url)), from + words.Length);
        _next    = style & ChatStyle.Headings;
        _typedTo = CaretIndex;
        Focus();
    }

    private int LineStart(int at) => at == 0 ? 0 : Said.LastIndexOf('\n', at - 1) + 1;
    private int LineEnd(int at) => Said.IndexOf('\n', at) is var end and >= 0 ? end : Said.Length;

    /// <summary>How much of a line's start says it is a quote or an item.</summary>
    private int LeadAt(string text, int at)
    {
        var end  = text.IndexOf('\n', at);
        var line = end < 0 ? text[at..] : text[at..end];
        if (line.StartsWith(ChatRich.Quote, StringComparison.Ordinal)) return ChatRich.Quote.Length;
        return ChatRich.ItemStart().Match(line) is { Success: true } item ? item.Length : 0;
    }

    // ── Keys ──────────────────────────────────────────────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift   = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var used    = true;
        switch (e.Key)
        {
            case Key.Enter when shift || IsArticle || e.KeyModifiers.HasFlag(KeyModifiers.Alt) || EnterKey.Breaks && !control: BreakLine(); break;
            case Key.Enter: Submitted?.Invoke(); break;
            case Key.Z when control && !shift: UndoLast(); break;
            case Key.Y when control: case Key.Z when control: RedoLast(); break;
            case Key.B when control && Formats: Toggle(ChatStyle.Bold); break;
            case Key.I when control && Formats: Toggle(ChatStyle.Italic); break;
            case Key.U when control && Formats: Toggle(ChatStyle.Underline); break;
            case Key.X when control && shift && Formats: Toggle(ChatStyle.Strike); break;
            case Key.C when control && shift && Formats: Toggle(ChatStyle.Code); break;
            case Key.K when control && Formats: LinkWanted?.Invoke(); break;
            case Key.Back when Formats && !IsCell && !control && Selected is var (rule, till) && rule == till && LineEnd(rule) == rule && Said[LineStart(rule)..rule] == ChatRich.Rule:
                Change(With(LineStart(rule), rule, "", default), LineStart(rule));
                break;
            case Key.Back when Formats && !IsCell && !control && Selected is var (at, to) && at == to && LineStart(at) is var start && at > start && LeadAt(Said, start) is var lead and > 0 && start + lead == at:
                Change(With(start, at, "", default), start);
                break;
            case Key.Tab when Formats && !control && Indent(shift): break;
            default: used = false; break;
        }
        if (used) { e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    private bool Indent(bool back)
    {
        var start = LineStart(CaretIndex);
        if (KindHere is not (ChatLineKind.Bullets or ChatLineKind.Numbers or ChatLineKind.Checks)) return false;
        if (back && !Said[start..].StartsWith("  ", StringComparison.Ordinal)) return true;
        Change(back ? With(start, start + 2, "", default) : With(start, start, "  ", default), Math.Max(start, CaretIndex + (back ? -2 : 2)));
        return true;
    }

    /// <summary>A new line, that goes on with the list, quote or code it is in. In one with nothing in it, that ends.</summary>
    public void BreakLine()
    {
        var (from, to) = Selected;
        var start = LineStart(from);
        if (!Formats) { Change(With(from, to, "\n", default), from + 1); return; }
        _next &= ~ChatStyle.Headings;   // What follows one is words again.

        if ((StyleHere & ChatStyle.Whole) is not ChatStyle.None and var whole)
        {
            if (from == to && start == from && from > 0 && from == Said.Length && Said[from - 1] == '\n')
            {
                var marks = _marks.ToList();
                marks[^1] = default;
                Change(new ChatRich(Said, marks), from);
                return;
            }
            Change(With(from, to, "\n", new ChatMark(whole)), from + 1);
            return;
        }

        var lead = LeadAt(Said, start);
        if (lead == 0 || from < start + lead) { Change(With(from, to, "\n", default), from + 1); return; }
        if (start + lead == from && LineEnd(from) == from) { Change(With(start, from, "", default), start); return; }

        var begins = Said.Substring(start, lead);
        if (ChatRich.ItemStart().Match(begins) is { Success: true } item && item.Groups[2].Value is var sign && int.TryParse(sign.TrimEnd('.'), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            begins = $"{item.Groups[1].Value}{(number + 1).ToString(CultureInfo.InvariantCulture)}. ";
        begins = begins.Replace(ChatRich.Done, ChatRich.Undone, StringComparison.Ordinal);
        Change(With(from, to, "\n" + begins, default), from + 1 + begins.Length);
    }

    /// <summary>A click on the box of a checklist's line ticks it, and one on a table opens it.</summary>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!Formats || IsCell || e.InitialPressMouseButton != MouseButton.Left || SelectionStart != SelectionEnd) return;
        // ⚠️ On the table itself: a click under the last line of all puts the caret into that line too.
        if (TableHere is not null && _presenter is { } drawn && e.GetPosition(drawn) is var at && at.Y <= drawn.TextLayout.Height) { WantTable(); return; }
        if (KindHere != ChatLineKind.Checks) return;
        var start = LineStart(CaretIndex);
        var box   = start + LeadAt(Said, start) - ChatRich.Undone.Length;
        if (CaretIndex > box + 1) return;
        Change(With(box, box + 1, Said[box] == ChatRich.Undone[0] ? ChatRich.Done[..1] : ChatRich.Undone[..1], default), box + ChatRich.Undone.Length);
    }

    // ── What is typed as Markdown, which some do without thinking ─────────────

    protected override void OnTextInput(TextInputEventArgs e)
    {
        _typing = true;
        try { base.OnTextInput(e); }
        finally { _typing = false; }
        if (e.Text is { Length: 1 } typed) Typed(typed[0]);
    }

    [GeneratedRegex(@"\*\*(?=\S)([^*\n]*\S)\*\*$|(?<![*\w\\])\*(?=\S)([^*\n]*\S)\*$|(?<![_\w])_(?=\S)([^_\n]*\S)_$|~~(?=\S)([^~\n]*\S)~~$|(?<!`)`([^`\n]+)`$")]
    private static partial Regex Signs();

    private static readonly ChatStyle[] SignStyles = [ChatStyle.Bold, ChatStyle.Italic, ChatStyle.Italic, ChatStyle.Strike, ChatStyle.Code];

    private void Typed(char typed)
    {
        var caret = CaretIndex;
        if (caret == 0 || caret > Said.Length) return;
        var here = _marks[caret - 1];
        if (here.Has(ChatStyle.Block) || here.Has(ChatStyle.Code) && typed != '`') return;

        if (typed == ':' && WritesEmojis && EmojiCodes.TypedAt(Said, caret - 1) is { } code && EmojiCodes.Of(code.Typed) is { } emoji) { Put(code.Start, caret, emoji); return; }
        if (!Formats || here.Has(ChatStyle.Raw)) return;   // A table is Markdown already.

        var start  = LineStart(caret);
        var before = Said[start..caret];
        if (!IsCell && TypedLine(typed, caret, start, before)) return;
        if (typed is not ('*' or '_' or '~' or '`') || Signs().Match(before) is not { Success: true } match) return;

        var which = Enumerable.Range(1, SignStyles.Length).First(i => match.Groups[i].Success);
        var words = match.Groups[which];
        var (from, first, last) = (start + match.Index, start + words.Index, start + words.Index + words.Length);
        if (_marks.Take(first).Skip(from).Any(m => m.Has(ChatStyle.Code))) return;
        var marks = _marks.GetRange(first, words.Length).Select(m => m with { Style = m.Style | SignStyles[which - 1] }).ToList();
        var all   = _marks.ToList();
        all.RemoveRange(from, caret - from);
        all.InsertRange(from, marks);
        Change(new ChatRich(Said[..from] + Said[first..last] + Said[caret..], all), from + words.Length);
        _next    = here.Style & ~SignStyles[which - 1];
        _typedTo = CaretIndex;
        LooksChanged?.Invoke();
    }

    /// <summary>What a line begins with, that makes something of the whole of it.</summary>
    private bool TypedLine(char typed, int caret, int start, string before)
    {
        if (typed == ' ' && before.TrimStart(' ') is "- " or "* ") { Change(With(caret - 2, caret, ChatRich.Bullet, default), caret); return true; }
        if (typed == ' ' && before is "> ") { Change(With(start, caret, ChatRich.Quote, default), start + ChatRich.Quote.Length); return true; }
        if (typed == ' ' && before is "# " or "## " or "### " or "#### ") { Change(With(start, caret, "", default), start); SetHeading(before.Length - 1); return true; }
        if (typed == ' ' && before is "• [ ] " or "• [x] ") { Change(With(start, caret, before[3] == ' ' ? ChatRich.Undone : ChatRich.Done, default), start + ChatRich.Undone.Length); return true; }
        if (typed == '-' && before == "---" && caret == LineEnd(caret)) { Change(With(start, caret, "", default), start); InsertRule(); return true; }
        if (typed == '`' && before == "```" && caret == LineEnd(caret))
        {
            Change(With(start, caret, "", default), start);
            _next    = ChatStyle.Block;
            _typedTo = CaretIndex;
            LooksChanged?.Invoke();
            return true;
        }
        return false;
    }
}

/// <summary>Draws what is written in a <see cref="ChatBox"/> with its looks. ⚠️ The base draws only one style, but lets another say how the text is laid out.</summary>
public sealed class ChatTextPresenter : TextPresenter
{
    private static readonly FontFamily Fixed = new("Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace");
    private static readonly FontFamily InColor = new("Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji");

    private Size _room;

    internal void Redraw() => InvalidateTextLayout();

    protected override Size MeasureOverride(Size availableSize)
    {
        _room = availableSize;
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Math.Abs(_room.Width - finalSize.Width) > 0.001) _room = new Size(Math.Ceiling(finalSize.Width), double.PositiveInfinity);
        return base.ArrangeOverride(finalSize);
    }

    protected override TextLayout CreateTextLayout()
    {
        var text = Text ?? "";
        if (TemplatedParent is not ChatBox box || text.Length == 0 && string.IsNullOrEmpty(PreeditText) || box.Marks.Count != text.Length) return base.CreateTextLayout();

        // Letters being composed are not in the text yet: they stand at the caret, underlined.
        var marks   = box.Marks.ToList();
        var preedit = PreeditText ?? "";
        var caret   = Math.Clamp(CaretIndex, 0, text.Length);
        text = text.Insert(caret, preedit);
        marks.InsertRange(caret, Enumerable.Repeat(caret > 0 ? marks[caret - 1] with { Url = null } : default, preedit.Length));

        var (drawn, bars) = Barred(text, marks);
        var emojis = new bool[text.Length];
        foreach (var (start, length) in EmojiCodes.In(text)) Array.Fill(emojis, true, start, length);

        var spans = new List<Avalonia.Utilities.ValueSpan<TextRunProperties>>();
        for (var at = 0; at < text.Length;)
        {
            var (mark, emoji, composed, sign) = At(at);
            var end = at + 1;
            while (end < text.Length && At(end) == (mark, emoji, composed, sign)) end++;
            if (mark != default || emoji || composed || sign) spans.Add(new Avalonia.Utilities.ValueSpan<TextRunProperties>(at, end - at, Looks(mark, emoji, composed, sign)));
            at = end;
        }
        return new TextLayout(drawn, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground, TextAlignment, TextWrapping,
            maxWidth: _room.Width == 0 ? double.PositiveInfinity : _room.Width, maxHeight: _room.Height == 0 ? double.PositiveInfinity : _room.Height,
            flowDirection: FlowDirection, lineHeight: LineHeight, letterSpacing: LetterSpacing, fontFeatures: FontFeatures, textStyleOverrides: spans);

        (ChatMark Mark, bool Emoji, bool Composed, bool Sign) At(int i) =>
            (marks[i], emojis[i], i >= caret && i < caret + preedit.Length, bars[i] || box.Formats && (text[i] is '•' or '▎' or '☐' or '☑' && (i == 0 || text[i - 1] is '\n' or ' ') || text[i] == ChatRich.Rule[0]));
    }

    /// <summary>A table's lines with lines in place of the signs that stand for them, and which those are. ⚠️ One for one, as the caret goes by the letter.</summary>
    private static (string Text, bool[] Bars) Barred(string text, List<ChatMark> marks)
    {
        var bars = new bool[text.Length];
        if (!marks.Any(m => m.Has(ChatStyle.Raw))) return (text, bars);
        var drawn = text.ToCharArray();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start) is var found and >= 0 ? found : text.Length;
            var row = text.AsSpan(start, end - start);
            if (start < end && marks[start].Has(ChatStyle.Raw) && row[0] == '|')
            {
                var under = row.IndexOfAnyExcept("|-: ") < 0 && row.Contains('-');
                var last  = row.TrimEnd().Length - 1;
                for (var i = 0; i < row.Length; i++)
                {
                    var bar = row[i] == '|' && (i == 0 || row[i - 1] != '\\');
                    if (!bar && !under) continue;
                    drawn[start + i] = !under ? '│' : !bar ? '─' : i == 0 ? '├' : i == last ? '┤' : '┼';
                    bars[start + i]  = true;
                }
            }
            start = end + 1;
        }
        return (new string(drawn), bars);
    }

    private GenericTextRunProperties Looks(ChatMark mark, bool emoji, bool composed, bool sign)
    {
        var code   = mark.Has(ChatStyle.Code) || mark.Has(ChatStyle.Block);
        var level  = ChatRich.Level(mark.Style);
        var weight = mark.Has(ChatStyle.Bold) ? FontWeight.Bold : level > 0 ? FontWeight.SemiBold : FontWeight;
        var face   = new Typeface(emoji ? InColor : code || mark.Has(ChatStyle.Raw) ? Fixed : FontFamily, mark.Has(ChatStyle.Italic) ? FontStyle.Italic : FontStyle, weight, FontStretch);
        var lines  = new TextDecorationCollection();
        if (composed || mark.Url is not null || mark.Has(ChatStyle.Underline)) lines.AddRange(TextDecorations.Underline);
        if (mark.Has(ChatStyle.Strike)) lines.AddRange(TextDecorations.Strikethrough);
        // As MarkdownStyles has them, for text of 12.
        var size  = FontSize * (level switch { 1 => 21, 2 => 16, 3 => 13, _ => 12 }) / 12 * (mark.Has(ChatStyle.Raised) || mark.Has(ChatStyle.Lowered) ? 0.75 : 1);
        var place = mark.Has(ChatStyle.Raised) ? BaselineAlignment.Superscript : mark.Has(ChatStyle.Lowered) ? BaselineAlignment.Subscript : BaselineAlignment.Baseline;
        var color = sign && mark.Has(ChatStyle.Raw) ? "TextFaintBrush" : mark.Url is not null ? "InfoBrush" : code || sign || level == 1 ? "AccentBrush" : mark.Has(ChatStyle.Strike) ? "TextFaintBrush" : level is 2 or 3 ? "TextBrightBrush" : level == 4 ? "TextMutedBrush" : mark.Has(ChatStyle.Highlight) ? "WarnBrush" : null;
        var under = code || mark.Has(ChatStyle.Raw) ? "SurfaceRaisedBrush" : mark.Has(ChatStyle.Highlight) ? "WarnSurfaceBrush" : null;
        return new GenericTextRunProperties(face, size, lines.Count > 0 ? lines : null, (color is null ? null : Brush(color)) ?? Foreground, under is null ? null : Brush(under), place, fontFeatures: FontFeatures);
    }

    private IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) ? found as IBrush : null;
}
