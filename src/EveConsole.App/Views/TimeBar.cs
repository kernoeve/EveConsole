using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using EveConsole.Services;
using EveConsole.Themes;

namespace EveConsole.Views;

/// <summary>How long something has left, in words with a bar under them: full when it starts, empty when it ends. Without words it is the bar alone.</summary>
public sealed class TimeBar : Grid
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<TimeBar, string?>(nameof(Text));
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>What is left, 0 to 100; null for no bar.</summary>
    public static readonly StyledProperty<double?> LeftProperty = AvaloniaProperty.Register<TimeBar, double?>(nameof(Left));
    public double? Left { get => GetValue(LeftProperty); set => SetValue(LeftProperty, value); }

    /// <summary>Little enough to need looking at.</summary>
    public static readonly StyledProperty<bool> IsShortProperty = AvaloniaProperty.Register<TimeBar, bool>(nameof(IsShort));
    public bool IsShort { get => GetValue(IsShortProperty); set => SetValue(IsShortProperty, value); }

    /// <summary>So little that it can't wait, or none.</summary>
    public static readonly StyledProperty<bool> IsUrgentProperty = AvaloniaProperty.Register<TimeBar, bool>(nameof(IsUrgent));
    public bool IsUrgent { get => GetValue(IsUrgentProperty); set => SetValue(IsUrgentProperty, value); }

    private readonly TextBlock   _text = new() { FontSize = FontSizes.Body, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly ProgressBar _bar  = new() { Minimum = 0, Maximum = 100, MinWidth = 0, MinHeight = 0, Height = 3 };

    public TimeBar()
    {
        RowDefinitions = new RowDefinitions("*,Auto");
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 8, 0);
        SetRow(_bar, 1);
        Children.Add(_text);
        Children.Add(_bar);
        Show();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == LeftProperty || change.Property == IsShortProperty || change.Property == IsUrgentProperty) Show();
    }

    private void Show()
    {
        _text.Text       = Text;
        _text.IsVisible  = !string.IsNullOrEmpty(Text);
        _text.Foreground = IsUrgent ? Palette.Bad : IsShort ? Palette.Warn : Palette.TextPrimary;
        _bar.IsVisible   = Left is not null;
        _bar.Value       = Math.Clamp(Left ?? 0, 0, 100);
        _bar.Foreground  = IsUrgent ? Palette.Bad : IsShort ? Palette.Warn : Palette.Info;
    }
}
