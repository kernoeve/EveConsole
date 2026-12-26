using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using EveConsole.Services.Online;
using ReactiveUI;

namespace EveConsole.Views;

/// <summary>Somebody the name being typed could be.</summary>
public sealed class NameSuggestion(OnlineCharacter who) : ReactiveObject
{
    private bool _current;

    public OnlineCharacter Who => who;
    public bool IsCurrent { get => _current; set => this.RaiseAndSetIfChanged(ref _current, value); }
}

/// <summary>
/// The list that comes up while a name is typed after an @ in a message box. ⚠️ Like <see cref="EmoteButton"/>, the
/// view the box is in hands its keys here first, through <see cref="HandleKey"/>.
/// </summary>
public partial class NameList : UserControl
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    private List<NameSuggestion> _found = [];
    private TextBox? _box;
    private Window? _window;
    private int _current, _asked;
    private string _dismissed = "";

    public NameList() => InitializeComponent();

    /// <summary>The box a chosen name goes into.</summary>
    public TextBox? Target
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

    private async Task UpdateAsync()
    {
        var asked = ++_asked;
        if (Find is null || Typed() is not { } typed) { CloseList(); _dismissed = ""; return; }
        if (typed.Start + typed.Typed == _dismissed) return;

        await Task.Delay(Pause);   // A name typed at once asks once.
        if (asked != _asked) return;
        var found = await Find(typed.Typed);
        if (asked != _asked) return;
        // ⚠️ A whole name already there is one that was chosen, and what follows is the rest of the message.
        if (found.Count == 0 || _box is not { IsEffectivelyVisible: true } || found.Any(f => typed.Typed.StartsWith(f.Name, StringComparison.CurrentCultureIgnoreCase))) { CloseList(); return; }

        _found   = [.. found.Select(f => new NameSuggestion(f))];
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
            case Key.Enter or Key.Tab: Accept(_found[_current].Who); break;
            case Key.Escape:
                if (Typed() is { } typed) _dismissed = typed.Start + typed.Typed;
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
        Accept(chosen.Who);
    }

    private void Accept(OnlineCharacter who)
    {
        var at = Typed();
        CloseList();
        if (_box is null || at is not { } typed) return;

        Chosen?.Invoke(who);
        var text   = _box.Text ?? "";
        var insert = $"@{who.Name} ";
        _box.Text       = text[..typed.Start] + insert + text[(typed.Start + 1 + typed.Typed.Length)..];
        _box.CaretIndex = typed.Start + insert.Length;
        _box.Focus();
    }
}
