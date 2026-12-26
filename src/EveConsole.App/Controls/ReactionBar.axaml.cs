using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;
using EveConsole.Views;

namespace EveConsole.Controls;

/// <summary>The reactions under a comment or a document, and the button to add one.</summary>
public partial class ReactionBar : UserControl
{
    private Flyout? _flyout;
    private ReactionPicker? _picker;

    public ReactionBar() => InitializeComponent();

    /// <summary>The picker, while it is open.</summary>
    public ReactionPicker? PickerShown => _flyout?.IsOpen == true ? _picker : null;

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (_flyout is null)
        {
            _picker = new ReactionPicker();
            _flyout = new Flyout { Content = _picker, Placement = PlacementMode.TopEdgeAlignedLeft };
            _picker.Picked += emoji =>
            {
                _flyout.Hide();
                Toggle(emoji);
            };
            // ⚠️ A flyout is a topmost window of its own and would otherwise sit over the next program.
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                void Away(object? s, EventArgs a) => _flyout.Hide();
                _flyout.Opened += (_, _) => window.Deactivated += Away;
                _flyout.Closed += (_, _) => window.Deactivated -= Away;
            }
        }
        _picker!.Reset();
        _flyout.ShowAt(AddButton);
    }

    private void OnChip(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ReactionChipVm chip }) Toggle(chip.Emoji);
    }

    private void Toggle(string emoji) => _ = (DataContext as ReactionsViewModel)?.ToggleAsync(emoji);
}
