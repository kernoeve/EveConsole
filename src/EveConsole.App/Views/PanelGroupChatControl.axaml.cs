using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using EveConsole.ViewModels;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>One group chat room on a panel. See <see cref="PanelGroupChatVm"/>.</summary>
public partial class PanelGroupChatControl : UserControl
{
    private readonly PanelGroupChatVm? _vm;

    public PanelGroupChatControl() => InitializeComponent();

    public PanelGroupChatControl(PanelGroupChatVm vm) : this()
    {
        _vm = vm;
        DataContext = vm;
        // Clicked into, it can be typed in, and what it shows has been read.
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            (TopLevel.GetTopLevel(this) as ClientPanelWindow)?.TakeFocus();
            vm.MarkRead();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_vm is null) return;
        _vm.ScrollToEndRequested += ScrollToEnd;
        _vm.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_vm is null) return;
        _vm.ScrollToEndRequested -= ScrollToEnd;
        _vm.Dispose();
    }

    private void ScrollToEnd() => OnUi.Post(() =>
    {
        if (_vm is { Lines.Count: > 0 } vm) LineList.ScrollIntoView(vm.Lines[^1]);
    }, DispatcherPriority.Background);
}
