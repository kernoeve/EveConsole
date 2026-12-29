using ReactiveUI.Avalonia.Reactive;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class ChatLogViewerView : ReactiveUserControl<ChatLogViewerViewModel>
{
    public ChatLogViewerView()
    {
        InitializeComponent();
    }
}
