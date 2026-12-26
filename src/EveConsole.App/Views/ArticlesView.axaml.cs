using Avalonia;
using Avalonia.Controls;
using EveConsole.Services.Online;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>Articles in their folders. Its view model reads them only while this is on screen.</summary>
public partial class ArticlesView : UserControl
{
    private ArticlesViewModel? _vm;
    private bool _attached;

    public ArticlesView() => InitializeComponent();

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
        var now = _attached ? DataContext as ArticlesViewModel : null;
        if (ReferenceEquals(now, _vm)) return;
        _vm?.Closed();
        _vm = now;
        if (now is null) return;
        now.Confirm   = CommunityDialogs.For(this).Confirm;
        now.AskFolder = async folder => TopLevel.GetTopLevel(this) is Window owner ? await new FolderDialog { DataContext = folder }.ShowDialog<FolderSet?>(owner) : null;
        now.AskGroups = async groups => { if (TopLevel.GetTopLevel(this) is Window owner) await new GroupsWindow { DataContext = groups }.ShowDialog(owner); };
        now.Opened();
    }
}
