using Avalonia.Controls;
using ReactiveUI.Avalonia.Reactive;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class ErrorLogView : ReactiveUserControl<ErrorLogViewModel>
{
    public ErrorLogView()
    {
        InitializeComponent();
    }
}
