using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>Chat on a server, for whoever runs it.</summary>
public partial class EveChatAdminWindow : Window
{
    private bool _asked, _asking;

    public EveChatAdminWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is not EveChatAdminViewModel vm) return;
            vm.Confirm = message => new ConfirmDialog(message).ShowDialog<bool>(this);
            _ = vm.LoadAsync();
        };
        Closing += OnClosing;
    }

    /// <summary>A topic written and not saved would be gone without a word: every channel has its own Save, which is easy to miss.</summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_asked || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown || DataContext is not EveChatAdminViewModel { Unsaved: { Count: > 0 } unsaved } vm) return;
        e.Cancel = true;
        if (_asking) return;   // Closed again while it asks or saves.
        _asking = true;
        try { if (!await SaveOrLeaveAsync(vm, unsaved)) return; }
        finally { _asking = false; }
        _asked = true;
        Close();
    }

    /// <summary>Whether the window may go: what was not saved now is, or is not wanted.</summary>
    private async Task<bool> SaveOrLeaveAsync(EveChatAdminViewModel vm, IReadOnlyList<ChatChannelEditVm> unsaved)
    {
        var save = await new ConfirmDialog(string.Format(CultureInfo.CurrentCulture, EveChatText.ConfirmUnsaved, string.Join(", ", unsaved.Select(c => c.Shown)))).ShowDialog<bool>(this);
        return !save || await vm.SaveUnsavedAsync();   // It says why not, and is still here to put right.
    }

    private void OnDone(object? sender, RoutedEventArgs e) => Close();
}
