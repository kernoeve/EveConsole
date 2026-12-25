using Avalonia;
using Avalonia.Controls;

namespace EveConsole.Views;

/// <summary>Markdown text, drawn: see <see cref="MarkdownRenderer"/>. Its styles are in MarkdownStyles.axaml.</summary>
public sealed class MarkdownView : ContentControl
{
    public static readonly StyledProperty<string?> SourceProperty = AvaloniaProperty.Register<MarkdownView, string?>(nameof(Source));

    public string? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    protected override Type StyleKeyOverride => typeof(ContentControl);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
            Content = string.IsNullOrEmpty(Source) ? null : MarkdownRenderer.Render(Source);
    }
}
