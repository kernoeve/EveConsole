using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>A chat picture at its full size, for one that has no address to open in a browser.</summary>
public partial class PictureWindow : Window
{
    private readonly byte[] _picture = [];

    public PictureWindow() => InitializeComponent();

    private PictureWindow(byte[] picture) : this()
    {
        _picture = picture;
        using var stream = new MemoryStream(picture);
        Shown.Source = new Bitmap(stream);
    }

    /// <summary>Opens a picture over the window it was clicked in, or in the browser when it is an ordinary link.</summary>
    public static async Task OpenAsync(ChatPictureVm picture, Control from)
    {
        if (!picture.IsPrivate) { ExternalLinks.Open(picture.Url); return; }
        if (await picture.WholeAsync() is { } bytes && TopLevel.GetTopLevel(from) is Window owner) new PictureWindow(bytes).Show(owner);
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        var kind = _picture is [0x89, ..] ? "png" : "jpg";
        if (await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = $"evechat.{kind}", DefaultExtension = kind }) is not { } file) return;
        await using var to = await file.OpenWriteAsync();
        await to.WriteAsync(_picture);
    }

    private void OnDone(object? sender, RoutedEventArgs e) => Close();
}
