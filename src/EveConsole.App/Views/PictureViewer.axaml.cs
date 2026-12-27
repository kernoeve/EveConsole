using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// A chat picture enlarged, over everything in the window it was clicked in. Escape, a click beside it, or its ×
/// puts it away.
/// </summary>
public partial class PictureViewer : UserControl
{
    private readonly OverlayLayer? _layer;
    private readonly Control? _from;
    private readonly IInputElement? _before;
    private byte[] _picture = [];

    public PictureViewer() => InitializeComponent();

    private PictureViewer(ChatPictureVm picture, OverlayLayer layer, Control from) : this()
    {
        (_layer, _from) = (layer, from);
        _before      = TopLevel.GetTopLevel(from)?.FocusManager?.GetFocusedElement();
        Shown.Source = picture.Picture;   // What the message shows of it, until all of it is here.
    }

    /// <summary>Enlarges a picture in the window it was clicked in, or opens it in the browser when it is an ordinary link.</summary>
    public static async Task OpenAsync(ChatPictureVm picture, Control at)
    {
        if (!picture.IsPrivate) { ExternalLinks.Open(picture.Url); return; }
        // ⚠️ It goes with the tool it is from, not with the message: that is made again whenever the list is scrolled.
        if (OverlayLayer.GetOverlayLayer(at) is not { } layer || at.FindAncestorOfType<UserControl>() is not { } from || layer.Children.OfType<PictureViewer>().Any()) return;

        var viewer = new PictureViewer(picture, layer, from);
        viewer.Open();
        if (await picture.WholeAsync() is { } bytes) viewer.Take(bytes);
    }

    private void Open()
    {
        _layer!.SizeChanged += OnRoom;
        _from!.DetachedFromVisualTree += OnToolGone;
        (Width, Height) = (_layer.Bounds.Width, _layer.Bounds.Height);
        _layer.Children.Add(this);
        Focus();
    }

    private void Take(byte[] bytes)
    {
        if (this.GetVisualParent() is null) return;   // Put away meanwhile.
        try
        {
            using var stream = new MemoryStream(bytes);
            Shown.Source = new Bitmap(stream);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException) { return; }   // The small one stays.
        _picture = bytes;
        SaveButton.IsEnabled = true;
    }

    private void Close()
    {
        if (_layer is null || !_layer.Children.Remove(this)) return;
        _layer.SizeChanged -= OnRoom;
        _from!.DetachedFromVisualTree -= OnToolGone;
        // ⚠️ Only the one made here: the small one is the message's, and still on the screen.
        var whole = _picture.Length > 0 ? Shown.Source as Bitmap : null;
        Shown.Source = null;
        whole?.Dispose();
        _before?.Focus();
    }

    private void OnRoom(object? sender, SizeChangedEventArgs e) => (Width, Height) = (e.NewSize.Width, e.NewSize.Height);
    private void OnToolGone(object? sender, VisualTreeAttachmentEventArgs e) => OnUi.Post(Close);
    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Handled = true;   // Nothing under it is meant.
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !ReferenceEquals(e.Source, Shown)) Close();
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var (bytes, kind) = (_picture, _picture is [0x89, ..] ? "png" : "jpg");   // A server keeps only these two.
        Problem.IsVisible = false;
        try
        {
            if (await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = $"evechat.{kind}", DefaultExtension = kind }) is not { } file) return;
            await using var to = await file.OpenWriteAsync();
            await to.WriteAsync(bytes);
        }
        catch (Exception ex) when (ChatComposer.IsFileTrouble(ex)) { (Problem.Text, Problem.IsVisible) = (ex.Message, true); }
    }
}
