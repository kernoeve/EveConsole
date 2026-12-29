using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Services.Pi;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>The Templates tab: the clipboard, the file windows, and structures dragged on the picture, all
/// of which need the view; everything else is <see cref="PiTemplatesViewModel"/>.</summary>
public partial class PiTemplatesView : UserControl
{
    public PiTemplatesView() => InitializeComponent();

    private PiTemplatesViewModel? Vm => DataContext as PiTemplatesViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
            vm.ShowConfirm = async message => TopLevel.GetTopLevel(this) is Window window && await new ConfirmDialog(message).ShowDialog<bool>(window);
    }

    // ── To and from the game ─────────────────────────────────────────────────

    private static FilePickerFileType Files => new("JSON") { Patterns = ["*.json", "*.txt"] };

    /// <summary>The game's own folder, where there is one.</summary>
    private static async Task<IStorageFolder?> GameFolderAsync(TopLevel top)
        => await Task.Run(PiTemplateLibrary.GameFolder) is { } folder ? await top.StorageProvider.TryGetFolderFromPathAsync(folder) : null;

    private async void OnPasteClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrWhiteSpace(text)) { vm.Say(PiText.TemplateClipboardEmpty); return; }
        await vm.AddAsync([(text, PiText.TemplateNewName)]);
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = PiText.TabTemplates, AllowMultiple = true, FileTypeFilter = [Files], SuggestedStartLocation = await GameFolderAsync(top),
        });
        var texts = new List<(string, string)>();
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file.Name);
            try
            {
                // A file far too long to be one is not read to its end: what is read is still refused as too long.
                await using var stream = await file.OpenReadAsync();
                using var reader = new StreamReader(stream);
                var buffer = new char[PiTemplateText.MaxText + 1];
                var read   = await reader.ReadBlockAsync(buffer);
                texts.Add((new string(buffer, 0, read), name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vm.Say(string.Format(PiText.TemplateRefused, name, ex.Message)); return; }
        }
        if (texts.Count > 0) await vm.AddAsync(texts);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { Editor: { } editor } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(PiTemplateText.Write(editor.Template));
        vm.Say(PiText.TemplateCopied);
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { Editor: { } editor } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var template = editor.Template;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = PiText.TabTemplates, SuggestedFileName = PiTemplateLibrary.FileName(template), DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }], SuggestedStartLocation = await GameFolderAsync(top),
        });
        if (file is null) return;
        try
        {
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(PiTemplateText.Write(template));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vm.Say(string.Format(PiText.TemplateRefused, file.Name, ex.Message)); }
    }

    // ── The picture ──────────────────────────────────────────────────────────

    // Which structure is held, and where it was taken hold of; it moves once the pointer has gone a little way.
    private (int Pin, Point From, bool Moving)? _held;

    private static (Border Disc, PiTemplateMapPin Pin, PiTemplateEditor Editor, Visual Map)? On(object? sender)
        => sender is Border { DataContext: PiTemplateMapPin pin } disc && disc.GetVisualAncestors().OfType<Panel>().FirstOrDefault(p => p.Name == "TemplateMap") is { DataContext: PiTemplateEditor editor } map ? (disc, pin, editor, map) : null;

    private void OnPinPressed(object? sender, PointerPressedEventArgs e)
    {
        if (On(sender) is not { } on || !e.GetCurrentPoint(on.Map).Properties.IsLeftButtonPressed) return;
        _held = (on.Pin.Index, e.GetPosition(on.Map), false);
        e.Pointer.Capture(on.Disc);
        on.Editor.Press(on.Pin.Index);
        e.Handled = true;
    }

    private void OnPinMoved(object? sender, PointerEventArgs e)
    {
        if (_held is not { } held || On(sender) is not { } on) return;
        var at = e.GetPosition(on.Map);
        if (!held.Moving && Math.Abs(at.X - held.From.X) + Math.Abs(at.Y - held.From.Y) < 5) return;
        _held = held with { Moving = true };
        on.Editor.Drag(held.Pin, at);
    }

    private void OnPinReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_held is not { } held) return;
        _held = null;
        e.Pointer.Capture(null);
        if (held.Moving && On(sender) is { } on) on.Editor.Drop(held.Pin);
    }

    private void OnLinkPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Panel { DataContext: PiTemplateMapLink link } && Vm?.Editor is { } editor) editor.PressLink(link);
    }

    private void OnBuildClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PiTemplateKind kind } && Vm?.Editor is { } editor) editor.Build(kind);
    }

    private void OnRemoveRouteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PiTemplateRouteRow row } && Vm?.Editor is { } editor) editor.RemoveRoute(row);
    }
}
