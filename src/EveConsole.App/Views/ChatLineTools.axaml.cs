using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>What was chosen for a message.</summary>
public enum ChatLineAct { React, Thread, Reply, Edit, Delete, More }

public sealed class ChatLineActEventArgs(ChatLineAct act, IChatLine line, string emoji = "") : RoutedEventArgs(ChatLineTools.ChosenEvent)
{
    public ChatLineAct Act => act;
    public IChatLine Line => line;
    public string Emoji => emoji;
}

/// <summary>
/// What can be done with a message, as icons over its corner while the pointer is on it. ⚠️ Seen through rather than
/// hidden the rest of the time: the list of emojis hangs on it, and goes when what it hangs on does.
/// </summary>
public partial class ChatLineTools : UserControl
{
    public static readonly RoutedEvent<ChatLineActEventArgs> ChosenEvent = RoutedEvent.Register<ChatLineTools, ChatLineActEventArgs>("Chosen", RoutingStrategies.Bubble);

    private Flyout? _emojis;
    private ReactionPicker? _picker;
    private Window? _window;

    public ChatLineTools() => InitializeComponent();

    private void Choose(ChatLineAct act, string emoji = "") { if (DataContext is IChatLine line) RaiseEvent(new ChatLineActEventArgs(act, line, emoji)); }

    private void OnQuick(object? sender, RoutedEventArgs e) { if (sender is Button { Content: string emoji }) Choose(ChatLineAct.React, emoji); }
    private void OnThread(object? sender, RoutedEventArgs e) => Choose(ChatLineAct.Thread);
    private void OnReply(object? sender, RoutedEventArgs e) => Choose(ChatLineAct.Reply);
    private void OnEdit(object? sender, RoutedEventArgs e) => Choose(ChatLineAct.Edit);
    private void OnDelete(object? sender, RoutedEventArgs e) => Choose(ChatLineAct.Delete);
    private void OnMore(object? sender, RoutedEventArgs e) => Choose(ChatLineAct.More);

    private void OnReact(object? sender, RoutedEventArgs e)
    {
        if (_emojis is null)
        {
            _picker = new ReactionPicker();
            _emojis = new Flyout { Content = _picker, Placement = PlacementMode.TopEdgeAlignedRight };
            _picker.Picked += emoji => { _emojis.Hide(); Choose(ChatLineAct.React, emoji); };
            _emojis.Opened += (_, _) => Classes.Set("open", true);
            _emojis.Closed += (_, _) => Classes.Set("open", false);
        }
        _picker!.Reset();
        _emojis.ShowAt(ReactButton);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // ⚠️ A flyout is a topmost window of its own: left open, it would sit over the next program.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        _emojis?.Hide();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => _emojis?.Hide();
}
