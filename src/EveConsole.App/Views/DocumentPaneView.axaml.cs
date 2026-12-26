using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>One shared document, read or written, beside a list or a tree of them.</summary>
public partial class DocumentPaneView : UserControl
{
    private DocumentPaneViewModel? _vm;

    public DocumentPaneView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as DocumentPaneViewModel;
        if (_vm is null) return;
        (_vm.Confirm, _vm.AskReport) = CommunityDialogs.For(this);
        _vm.AskFolder = CommunityDialogs.PickFolder(this);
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
