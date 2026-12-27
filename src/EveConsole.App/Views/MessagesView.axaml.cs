using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// Direct messages from every service: a tool like any other, so it can sit in a tab or be dragged out to a window of
/// its own. Tells the view model whether it can be seen, because that decides what counts as read.
/// </summary>
public partial class MessagesView : UserControl
{
    private MessagesTabVm? _watching;
    private MessagesViewModel? _vm;
    private Window? _window;

    public MessagesView()
    {
        InitializeComponent();

        DraftBox.KeyFirst += OnDraftKey;
        AddHandler(ChatLineTools.ChosenEvent, OnLineTool);
        // ⚠️ On the way down: a message's text has a menu of its own, which would otherwise be the one to come up.
        LineList.AddHandler(ContextRequestedEvent, OnLineMenu, RoutingStrategies.Tunnel);
        FindBox.AddHandler(KeyDownEvent, OnFindKey, RoutingStrategies.Tunnel);

        DataContextChanged += (_, _) => Adopt(DataContext as MessagesViewModel);
    }

    private void Adopt(MessagesViewModel? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;

        _vm = vm;
        if (vm is null) return;

        vm.PropertyChanged += OnVmChanged;
        if (this.IsAttachedToVisualTree()) Arrive();
        Watch(vm.SelectedTab);
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessagesViewModel.SelectedTab)) Watch(_vm?.SelectedTab);

        // The point of pressing the button is to type a name.
        if (e.PropertyName == nameof(MessagesViewModel.IsFinding) && _vm is { IsFinding: true })
            OnUi.Post(() => FindBox.Focus(), DispatcherPriority.Background);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Dragged out to another window, it arrives here again with that one.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.Activated   += OnWindowActivated;
            _window.Deactivated += OnWindowDeactivated;
        }
        ChatPictureVm.AnyShown += OnPictureShown;
        Arrive();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_window is not null)
        {
            _window.Activated   -= OnWindowActivated;
            _window.Deactivated -= OnWindowDeactivated;
        }
        ChatPictureVm.AnyShown -= OnPictureShown;
        _window = null;
        if (_vm is not null) _vm.IsBeingLookedAt = false;
    }

    // ── Pictures in messages ──────────────────────────────────────────────────

    private void OnShowPicture(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatPictureVm picture }) picture.Show();
    }

    private void OnOpenPicture(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatPictureVm picture } at) _ = PictureViewer.OpenAsync(picture, at);
    }

    /// <summary>A picture arriving grows its line: a chat read at its end stays there, one scrolled back is left alone.</summary>
    private void OnPictureShown()
    {
        if (LineList.Scroll is { } scroll && scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height < ChatPictureVm.MostHeight + 120)
            ScrollToEnd();
    }


    private void Arrive()
    {
        if (_vm is not { } vm) return;

        vm.Confirm = AskAsync;
        vm.IsBeingLookedAt = _window?.IsActive ?? true;
        _ = vm.RestoreTabsAsync();
        ScrollToEnd();
    }

    // ⚠️ By which event, not by asking the window: it raises Activated before its IsActive turns true.
    private void OnWindowActivated(object? sender, EventArgs e) { if (_vm is not null) _vm.IsBeingLookedAt = true; }
    private void OnWindowDeactivated(object? sender, EventArgs e) { if (_vm is not null) _vm.IsBeingLookedAt = false; }

    private void Watch(MessagesTabVm? tab)
    {
        if (_watching is not null) _watching.ScrollToEndRequested -= ScrollToEnd;
        _watching = tab;
        if (tab is not null)
        {
            tab.ScrollToEndRequested += ScrollToEnd;
            ScrollToEnd();
        }
    }

    private void ScrollToEnd() => OnUi.Post(() =>
    {
        if (_watching is { Lines.Count: > 0 } tab) LineList.ScrollIntoView(tab.Lines[^1]);
    }, DispatcherPriority.Background);

    /// <summary>Up in an empty box changes this account's latest message, where it stands; Escape stops replying.</summary>
    private void OnDraftKey(object? sender, KeyEventArgs e)
    {
        if (_watching is not { } tab) return;
        if (e is { Key: Key.Up, KeyModifiers: KeyModifiers.None } && DraftBox.Value.Length == 0 && tab.BeginEditLast() is { } line) { e.Handled = true; Changing(line); }
        else if (e.Key == Key.Escape && tab.HasDraftBar) { e.Handled = true; tab.CancelReply(); }
    }

    /// <summary>Brings a message being changed into sight, and the keyboard back to the box below once that is over.</summary>
    private void Changing(MessagesLineVm line)
    {
        if (line.Edit is not { } edit) return;
        edit.Closed += DraftBox.Write;
        LineList.ScrollIntoView(line);
    }

    private void OnFindKey(object? sender, KeyEventArgs e)
    {
        if (_vm is not { } vm) return;

        if (e.Key == Key.Enter) { e.Handled = true; _ = vm.StartWithFirstFoundAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; vm.IsFinding = false; }
    }

    private void OnPersonTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: MessagesPersonVm person } && _vm is { } vm) _ = vm.StartConversationAsync(person);
    }

    private void OnCloseTab(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: MessagesTabVm tab }) _vm?.CloseTab(tab);
    }

    // ── What can be done with a message ───────────────────────────────────────

    /// <summary>The message a control under it belongs to.</summary>
    private static T? LineOf<T>(object? sender) where T : class =>
        (sender as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<T>().FirstOrDefault();

    private void OnLineTool(object? sender, ChatLineActEventArgs e)
    {
        if (e.Line is not MessagesLineVm line || _watching is not { } tab) return;
        e.Handled = true;
        switch (e.Act)
        {
            case ChatLineAct.React:  _ = tab.ToggleReactionAsync(line, e.Emoji); break;
            case ChatLineAct.Reply:  tab.BeginReply(line); DraftBox.Write(); break;
            case ChatLineAct.Edit:   tab.BeginEdit(line); Changing(line); break;
            case ChatLineAct.Delete: _ = DeleteAsync(tab, line); break;
            case ChatLineAct.More:   ShowLineMenu((Control)e.Source!, line); break;
        }
    }

    private async Task DeleteAsync(MessagesTabVm tab, MessagesLineVm line)
    {
        if (await AskAsync(EveConsole.Localization.JabberText.ConfirmDeleteOwn)) await tab.DeleteOwnAsync(line);
    }

    private void OnLineMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (LineOf<MessagesLineVm>(e.Source) is not { HasSaid: true } line || ChatMenus.IsOnSelection(e)) return;
        e.Handled = true;
        ShowLineMenu((Control)sender!, line);
    }

    private void ShowLineMenu(Control at, MessagesLineVm line)
    {
        if (line.Said is { } said && _watching is { } tab) ChatMenus.Show(at, ChatMenus.ForMessage(this, said, text => tab.StatusText = text, null));
    }

    private void OnCancelReply(object? sender, RoutedEventArgs e) => _watching?.CancelReply();

    private void OnReactionChip(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ReactionChipVm chip } && LineOf<MessagesLineVm>(sender) is { } line && _watching is { } tab)
            _ = tab.ToggleReactionAsync(line, chip.Emoji);
    }

    /// <summary>Opens a link from a message in the browser. Only web addresses ever become links.</summary>
    private void OnOpenLink(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string url } && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
            ExternalLinks.Open(url);
    }

    private async Task<bool> AskAsync(string message)
    {
        // ⚠️ No window means nobody to ask, so nothing that cannot be undone goes ahead.
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        return await new ConfirmDialog(message).ShowDialog<bool>(owner);
    }
}
