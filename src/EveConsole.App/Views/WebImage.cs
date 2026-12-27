using Avalonia;
using Avalonia.Controls;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>A picture from EVE's image server by its path there ("types/34/icon?size=32"), fetched once something shows it: a list draws only the rows in view.</summary>
public sealed class WebImage
{
    private WebImage() { }

    public static readonly AttachedProperty<string?> PathProperty = AvaloniaProperty.RegisterAttached<WebImage, Image, string?>("Path");

    public static void SetPath(Image e, string? v) => e.SetValue(PathProperty, v);
    public static string? GetPath(Image e) => e.GetValue(PathProperty);

    static WebImage() => PathProperty.Changed.AddClassHandler<Image>((image, e) => _ = LoadAsync(image, e.NewValue as string));

    private static async Task LoadAsync(Image image, string? path)
    {
        image.Source = null;
        if (string.IsNullOrEmpty(path)) return;
        var picture = await EveImageCache.GetAsync($"https://images.evetech.net/{path}");
        // A list gives a row another thing to show while its picture is on the way.
        await OnUi.InvokeAsync(() => { if (GetPath(image) == path) image.Source = picture; });
    }
}
