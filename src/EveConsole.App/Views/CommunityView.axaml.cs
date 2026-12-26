using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>What everybody has shared. Its view model reads it only while this is on screen.</summary>
public partial class CommunityView : UserControl
{
    private CommunityViewModel? _vm;
    private bool _attached;

    public CommunityView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Follow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        Follow();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow();
    }

    private void Follow()
    {
        var now = _attached ? DataContext as CommunityViewModel : null;
        if (ReferenceEquals(now, _vm)) return;
        _vm?.Closed();
        _vm = now;
        if (now is null) return;
        (now.Confirm, now.AskReport) = CommunityDialogs.For(this);
        now.Opened();
    }

    private void OnAddLinkClick(object? sender, RoutedEventArgs e) => _ = AddLinkAsync();

    /// <summary>Enter in the box adds, like the button.</summary>
    private void OnLinkKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = AddLinkAsync();
    }

    /// <summary>Adds, then empties the box itself when that worked: its text binding has nothing new
    /// to push when the view model's text was already empty.</summary>
    private async Task AddLinkAsync()
    {
        if (_vm is not { } vm) return;
        await vm.AddLinkAsync();
        if (vm.LinkText.Length > 0) return;
        LinkBox.SelectedItem = null;
        LinkBox.Text = "";
    }
}
