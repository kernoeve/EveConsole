using ReactiveUI.Avalonia;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class AgentUsageView : ReactiveUserControl<AgentUsageViewModel>
{
    public AgentUsageView()
    {
        InitializeComponent();
    }
}
