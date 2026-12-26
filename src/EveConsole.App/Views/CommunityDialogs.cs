using Avalonia.Controls;
using EveConsole.Services.Online;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>What the community screens ask, over the window they are in.</summary>
internal static class CommunityDialogs
{
    public static (Func<string, Task<bool>> Confirm, Func<string, Task<ReportRequest?>> AskReport) For(Control view) =>
    (
        async message => TopLevel.GetTopLevel(view) is Window owner && await new ConfirmDialog(message).ShowDialog<bool>(owner),
        async author => TopLevel.GetTopLevel(view) is Window owner ? await new ReportDialog(author).ShowDialog<ReportRequest?>(owner) : null
    );

    public static Func<IReadOnlyList<FolderChoice>, string?, Task<FolderChoice?>> PickFolder(Control view) =>
        async (folders, now) => TopLevel.GetTopLevel(view) is Window owner ? await new PickFolderDialog(folders, now).ShowDialog<FolderChoice?>(owner) : null;

    public static Func<IReadOnlyList<DocumentRowVm>, string, Task<DocumentRowVm?>> PickArticle(Control view) =>
        async (articles, subject) => TopLevel.GetTopLevel(view) is Window owner ? await new LinkArticleDialog(articles, subject).ShowDialog<DocumentRowVm?>(owner) : null;
}
