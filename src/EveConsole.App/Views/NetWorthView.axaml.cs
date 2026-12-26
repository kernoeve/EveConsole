using Avalonia.Controls;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class NetWorthView : UserControl
{
    private bool _initialized;

    public NetWorthView()
    {
        InitializeComponent();
        this.AfterBeingAway(Returning.Stale, () => { if (DataContext is NetWorthViewModel vm) _ = vm.ReloadAsync(); });
        DataContextChanged += async (_, _) =>
        {
            if (!_initialized && DataContext is NetWorthViewModel vm)
            {
                _initialized = true;
                await vm.InitializeAsync();
            }
        };
    }
}
