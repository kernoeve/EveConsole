using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>
/// The button that shows a screen's less used filters, which bind their panel's IsVisible to its IsChecked. Closed, it says how
/// many of them are doing something, so nothing narrows a list unseen. Open or closed is kept on this computer.
/// </summary>
public sealed class MoreFilters : ToggleButton
{
    /// <summary>How many of the filters behind it are set.</summary>
    public static readonly StyledProperty<int> InUseProperty = AvaloniaProperty.Register<MoreFilters, int>(nameof(InUse));
    public int InUse { get => GetValue(InUseProperty); set => SetValue(InUseProperty, value); }

    /// <summary>The screen, for what is kept.</summary>
    public static readonly StyledProperty<string> KeptAsProperty = AvaloniaProperty.Register<MoreFilters, string>(nameof(KeptAs), "");
    public string KeptAs { get => GetValue(KeptAsProperty); set => SetValue(KeptAsProperty, value); }

    // Looks like the buttons beside it: the arrow says whether it is open.
    protected override Type StyleKeyOverride => typeof(Button);

    public MoreFilters() => Say();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KeptAsProperty) IsChecked = UiState.GetBool(Key, false);
        if (change.Property == IsCheckedProperty && KeptAs.Length > 0) UiState.SetBool(Key, IsChecked == true);
        if (change.Property == InUseProperty || change.Property == IsCheckedProperty) Say();
    }

    private string Key => "more_filters." + KeptAs;

    private void Say() => Content = (InUse > 0 ? string.Format(CommonText.MoreFiltersInUse, InUse) : CommonText.MoreFilters) + (IsChecked == true ? "  ▴" : "  ▾");
}
