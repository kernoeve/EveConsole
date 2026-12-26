using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class SystemSignaturesView : UserControl
{
    private TopLevel? _top;

    public SystemSignaturesView() => InitializeComponent();

    // The window hears Ctrl+V, not the view: right after opening the tab nothing in it has the focus.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnKeyDownAnywhere, RoutingStrategies.Bubble);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnKeyDownAnywhere);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    private async void OnKeyDownAnywhere(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !IsEffectivelyVisible || _top is not { } top || top.FocusManager?.GetFocusedElement() is TextBox) return;
        if (this.GetPlatformSettings()?.HotkeyConfiguration.Paste.Any(g => g.Matches(e)) != true) return;
        e.Handled = true;
        await PasteAsync();
    }

    private async void OnPaste(object? sender, RoutedEventArgs e) => await PasteAsync();

    private async Task PasteAsync()
    {
        if (DataContext is not SystemSignaturesViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        string? text;
        // Another program can be holding the clipboard: the same as nothing on it, and the tab says so.
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { text = null; }
        await vm.PasteAsync(text);
    }
}
