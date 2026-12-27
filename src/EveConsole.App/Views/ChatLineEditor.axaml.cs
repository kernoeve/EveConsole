using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>A message being changed, in the place it has in the conversation. Enter saves, Escape leaves it as it was.</summary>
public partial class ChatLineEditor : UserControl
{
    public ChatLineEditor()
    {
        InitializeComponent();
        Writing.Submitted    += () => _ = Edit?.SaveAsync();
        Writing.PersonChosen  = who => Edit?.PersonChosen?.Invoke(who);
        Writing.KeyFirst     += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Edit?.Cancel();
        };
    }

    private ChatLineEdit? Edit => DataContext as ChatLineEdit;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnterKey.Changed += ShowKeys;
        ShowKeys();
        // ⚠️ Once: scrolled away and back it is made again, and must not take the keyboard from elsewhere.
        OnUi.Post(() =>
        {
            if (Edit is not { IsNew: true } edit) return;
            edit.IsNew = false;
            Writing.Write();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        EnterKey.Changed -= ShowKeys;
    }

    private void ShowKeys() => Keys.Text = EnterKey.Breaks ? EveChatText.EditHintBreaks : EveChatText.EditHint;

    private void OnSave(object? sender, RoutedEventArgs e) => _ = Edit?.SaveAsync();
    private void OnCancel(object? sender, RoutedEventArgs e) => Edit?.Cancel();
}
