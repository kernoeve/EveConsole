using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class SkillPlansView : UserControl
{
    public SkillPlansView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not SkillPlansViewModel vm) return;
        // Owned by whichever window the tool is in: the main one, or its own.
        vm.AskName = async (title, name) => TopLevel.GetTopLevel(this) is Window owner
            ? await new NameDialog(title, CharactersText.PlanName, name.Length == 0 ? null : name).ShowDialog<string?>(owner) : null;
        vm.Confirm = async (title, question) => TopLevel.GetTopLevel(this) is Window owner
            && await new ConfirmDialog(question, title: title).ShowDialog<bool>(owner);
    }

    private void OnOpenSkill(object? sender, RoutedEventArgs e)
    {
        switch ((sender as Control)?.DataContext)
        {
            case PlanLevelRow row:  row.OpenItem(); break;
            case QueueLevelRow row: row.OpenItem(); break;
        }
    }

    private async void OnCopy(object? sender, RoutedEventArgs e) => await SkillsNeededPanel.CopyAsync(this, (DataContext as SkillPlansViewModel)?.ToCopy());
}
