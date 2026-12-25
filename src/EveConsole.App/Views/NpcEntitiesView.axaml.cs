using ReactiveUI.Avalonia;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class NpcEntitiesView : ReactiveUserControl<NpcEntitiesViewModel>
{
    public NpcEntitiesView() => InitializeComponent();
}
