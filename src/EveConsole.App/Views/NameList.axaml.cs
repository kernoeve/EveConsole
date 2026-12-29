using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.Views;

/// <summary>Somebody the name being typed could be, or an emoji its code could.</summary>
public sealed class NameSuggestion(OnlineCharacter? who, string emoji = "", string code = "") : ReactiveObject
{
    private bool _current;

    public OnlineCharacter? Who => who;
    public string Emoji => emoji;
    public bool IsEmoji => who is null;
    public string Text => who?.Name ?? $":{code}:";
    public bool IsCurrent { get => _current; set => this.RaiseAndSetIfChanged(ref _current, value); }
}

/// <summary>
/// The list that comes up in a message box while a name is typed after an @, or an emoji's code after a colon. ⚠️ Like <see cref="EmoteButton"/>, the
/// view the box is in hands its keys here first, through <see cref="HandleKey"/>.
/// </summary>
public partial class NameList : UserControl
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    private List<NameSuggestion> _found = [];
    private ChatBox? _box;
    private Window? _window;
    private int _current, _asked;
    private string _dismissed = "";

    /// <summary>It has something to choose from, and takes the arrows, Tab and Enter.</summary>
    public bool IsOpen => Suggest.IsOpen;

    public NameList() => InitializeComponent();

    /// <summary>The box a chosen name goes into.</summary>
    public ChatBox? Target
    {
        get => _box;
        set
        {
            if (_box is not null) { _box.PropertyChanged -= OnBoxChanged; _box.LostFocus -= OnBoxLostFocus; }
            _box = value;
            if (_box is not null) { _box.PropertyChanged += OnBoxChanged; _box.LostFocus += OnBoxLostFocus; }
        }
    }

    /// <summary>Finds people by the part of a name typed so far.</summary>
    public Func<string, Task<IReadOnlyList<OnlineCharacter>>>? Find { get; set; }

    /// <summary>Told who was chosen: what goes in the box is only their name.</summary>
    public Action<OnlineCharacter>? Chosen { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // ⚠️ A popup is a topmost window of its own: left open when the person goes to another program, it sits over that program.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        CloseList();
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => CloseList();

    private void OnBoxChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty || e.Property == TextBox.CaretIndexProperty) _ = UpdateAsync();
    }

    private void OnBoxLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        // After a moment: a press on the list would otherwise close it before it counts.
        DispatcherTimer.RunOnce(() => { if (_box is { IsFocused: false }) CloseList(); }, Pause);

    private (int Start, string Typed)? Typed() => _box is null ? null : ChatWords.NameTyped(_box.Text ?? "", _box.CaretIndex);

    private const int MostEmojis = 8;

    private (int Start, string Typed)? Code() => _box is { WritesEmojis: true } ? EmojiCodes.TypedAt(_box.Text ?? "", _box.CaretIndex) : null;

    private async Task UpdateAsync()
    {
        var asked = ++_asked;
        if (Code() is { } code)
        {
            if (":" + code.Typed == _dismissed) return;
            Show([.. EmojiCodes.Beginning(code.Typed, MostEmojis).Select(e => new NameSuggestion(null, e.Emoji, e.Code))]);
            return;
        }
        if (Find is null || Typed() is not { } typed) { CloseList(); _dismissed = ""; return; }
        if (typed.Start + typed.Typed == _dismissed) return;

        await Task.Delay(Pause);   // A name typed at once asks once.
        if (asked != _asked) return;
        var found = await Find(typed.Typed);
        if (asked != _asked) return;
        // ⚠️ A whole name already there is one that was chosen, and what follows is the rest of the message.
        if (found.Any(f => typed.Typed.StartsWith(f.Name, StringComparison.CurrentCultureIgnoreCase))) { CloseList(); return; }

        Show([.. found.Select(f => new NameSuggestion(f))]);
    }

    private void Show(List<NameSuggestion> found)
    {
        if (found.Count == 0 || _box is not { IsEffectivelyVisible: true }) { CloseList(); return; }
        _found   = found;
        _current = 0;
        _found[0].IsCurrent     = true;
        Names.ItemsSource       = _found;
        Suggest.PlacementTarget = _box;
        Suggest.IsOpen          = true;
    }

    private void CloseList()
    {
        if (Suggest.IsOpen) Suggest.IsOpen = false;
        _found = [];
    }

    /// <summary>Up, Down, Enter, Tab and Escape while the list is open. True when the key was used here.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (!Suggest.IsOpen || _found.Count == 0) return false;

        switch (e.Key)
        {
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            case Key.Enter or Key.Tab: Accept(_found[_current]); break;
            case Key.Escape:
                if (Code() is { } code) _dismissed = ":" + code.Typed;
                else if (Typed() is { } typed) _dismissed = typed.Start + typed.Typed;
                CloseList();
                break;
            default: return false;
        }
        e.Handled = true;
        return true;
    }

    private void Move(int by)
    {
        _found[_current].IsCurrent = false;
        _current = (_current + by + _found.Count) % _found.Count;
        _found[_current].IsCurrent = true;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: NameSuggestion chosen }) return;
        e.Handled = true;
        Accept(chosen);
    }

    private void Accept(NameSuggestion chosen)
    {
        var (code, at) = (Code(), Typed());
        CloseList();
        if (chosen.Who is not { } who)
        {
            if (code is { } c) _box?.Put(c.Start, c.Start + 1 + c.Typed.Length, chosen.Emoji);
            return;
        }
        if (_box is null || at is not { } typed) return;

        Chosen?.Invoke(who);
        _box.Put(typed.Start, typed.Start + 1 + typed.Typed.Length, $"@{who.Name} ");
    }
}
