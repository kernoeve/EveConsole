using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace EveConsole.Views;

/// <summary>Where an article is written as it will look. What it holds is Markdown, which nobody has to see.</summary>
public partial class ArticleEditor : UserControl
{
    public static readonly StyledProperty<string> ValueProperty = AvaloniaProperty.Register<ArticleEditor, string>(nameof(Value), "", defaultBindingMode: BindingMode.TwoWay, coerce: (_, v) => v ?? "");

    public ArticleEditor()
    {
        InitializeComponent();
        Writing.Bind(ChatBox.ValueProperty, new Binding(nameof(Value)) { Source = this, Mode = BindingMode.TwoWay });
        Writing.PastingFromClipboard += OnPasting;
        Formatting.Box = Writing;
        Table.Box      = Writing;
        Table.Writing += cell => Formatting.Box = cell ?? Writing;
        AddHandler(KeyDownEvent, (_, e) => Table.HandleKey(e), RoutingStrategies.Tunnel);
    }

    public string Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>The box itself.</summary>
    public ChatBox Box => Writing;

    private async void OnPasting(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        e.Handled = true;   // ⚠️ Decided before looking, as the looking waits.
        Say("");
        try { if (await clipboard.TryGetTextAsync() is { Length: > 0 } text) Writing.PutCopied(text); }
        catch (Exception ex) when (ChatComposer.IsFileTrouble(ex)) { Say(ex.Message); }
    }

    private void Say(string problem) { Problem.Text = problem; Problem.IsVisible = problem.Length > 0; }
}
