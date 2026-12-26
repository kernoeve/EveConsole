using Avalonia;
using Avalonia.Controls;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>The comments on one thing. Its view model reads them only while this is on screen.</summary>
public partial class CommunityPanelView : UserControl
{
    private CommunityPanelViewModel? _vm;
    private bool _attached;

    public CommunityPanelView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Follow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        Follow();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow();
    }

    private void Follow()
    {
        var now = _attached ? DataContext as CommunityPanelViewModel : null;
        if (ReferenceEquals(now, _vm)) return;
        _vm?.Closed();
        _vm = now;
        if (now is null) return;
        (now.Confirm, now.AskReport) = CommunityDialogs.For(this);
        now.AskArticle = CommunityDialogs.PickArticle(this);
        now.Opened();
    }
}
