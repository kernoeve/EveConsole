using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Companion;

namespace EveConsole.Mobile;

/// <summary>A picture in something said, which the PC gets.</summary>
public sealed class ImageVm : Observable
{
    private readonly ScreenImage _image;
    private readonly PageViewModel _page;

    public ImageVm(ScreenImage image, PageViewModel page)
    {
        (_image, _page) = (image, page);
        Open = new(() => IsFailed ? LoadAsync() : Look());
        _ = LoadAsync();
    }

    /// <summary>In full, or when it did not come, another try.</summary>
    public Tap  Open { get; }
    public Size Of => _image is { Width: > 0, Height: > 0 } ? new(_image.Width, _image.Height) : new(240, 160);

    private Bitmap? _picture;
    public Bitmap? Picture { get => _picture; private set => Set(ref _picture, value); }
    private bool _isFailed;
    public bool IsFailed { get => _isFailed; private set => Set(ref _isFailed, value); }

    private async Task LoadAsync()
    {
        IsFailed = false;
        Picture  = await _page.PictureAsync(_image, whole: false);
        IsFailed = Picture is null;
    }

    private Task Look()
    {
        _page.Look(_image, Picture);
        return Task.CompletedTask;
    }
}

/// <summary>One picture, on the whole of the screen.</summary>
public sealed class PictureViewModel : Observable
{
    public PictureViewModel(PhoneViewModel app, Bitmap? small, Func<Task<Bitmap?>> whole)
    {
        Back     = new(() => { app.Back(); });
        _picture = small;
        _ = LoadAsync(whole);
    }

    public Tap Back { get; }

    private Bitmap? _picture;
    /// <summary>The small one until the whole of it is there.</summary>
    public Bitmap? Picture { get => _picture; private set => Set(ref _picture, value); }
    private bool _isLoading = true;
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    private async Task LoadAsync(Func<Task<Bitmap?>> whole)
    {
        if (await whole() is { } picture) Picture = picture;
        IsLoading = false;
    }
}

/// <summary>As large as there is room for, and no larger than it is: the room is there before the picture, so that nothing moves when it comes.</summary>
public sealed class PictureFrame : Decorator
{
    private const double MostWidth = 300, MostHeight = 320;

    public static readonly StyledProperty<Size> OfProperty = AvaloniaProperty.Register<PictureFrame, Size>(nameof(Of));
    public Size Of { get => GetValue(OfProperty); set => SetValue(OfProperty, value); }

    static PictureFrame() => AffectsMeasure<PictureFrame>(OfProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        var scale = Math.Min(1, Math.Min(Math.Min(MostWidth, availableSize.Width) / Math.Max(1, Of.Width), MostHeight / Math.Max(1, Of.Height)));
        // Never too little to tap.
        var size  = new Size(Math.Min(availableSize.Width, Math.Max(48, Of.Width * scale)), Math.Max(48, Of.Height * scale));
        Child?.Measure(size);
        return size;
    }
}

/// <summary>A picture to look at closely: two fingers make it larger and move it, one moves it, two taps go in and out again.</summary>
public sealed class ZoomPicture : Control
{
    private const double Most = 8, TwoTaps = 2.5;

    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<ZoomPicture, Bitmap?>(nameof(Source));
    public Bitmap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    private readonly Dictionary<int, Point> _fingers = [];
    private Vector _moved;

    static ZoomPicture() => AffectsRender<ZoomPicture>(SourceProperty);

    public ZoomPicture()
    {
        ClipToBounds = true;
        DoubleTapped += (_, e) => ZoomBy(Zoom > 1 ? 1 / Zoom : TwoTaps, e.GetPosition(this));
    }

    /// <summary>1 when all of it is seen.</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>Where it is drawn.</summary>
    internal Rect Drawn
    {
        get
        {
            if (Source is not { } picture || Bounds.Width <= 0 || Bounds.Height <= 0) return default;
            var fit  = Math.Min(Bounds.Width / picture.Size.Width, Bounds.Height / picture.Size.Height) * Zoom;
            var size = picture.Size * fit;
            return new Rect(new Point((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2) + _moved, size);
        }
    }

    /// <summary>Larger or smaller, what is at this place staying there.</summary>
    internal void ZoomBy(double by, Point at)
    {
        by = Math.Clamp(Zoom * by, 1, Most) / Zoom;
        var middle = new Point(Bounds.Width / 2, Bounds.Height / 2);
        _moved = (at - middle) * (1 - by) + _moved * by;
        Zoom *= by;
        Settle();
    }

    /// <summary>Never moved further than its edge.</summary>
    private void Settle()
    {
        var size = Drawn.Size;
        var (x, y) = (Math.Max(0, (size.Width - Bounds.Width) / 2), Math.Max(0, (size.Height - Bounds.Height) / 2));
        _moved = new(Math.Clamp(_moved.X, -x, x), Math.Clamp(_moved.Y, -y, y));
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // so that all of it can be touched
        if (Source is not { } picture) return;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality })) context.DrawImage(picture, Drawn);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Settle();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _fingers[e.Pointer.Id] = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_fingers.TryGetValue(e.Pointer.Id, out var was)) return;
        var now = e.GetPosition(this);
        var other = _fingers.Where(f => f.Key != e.Pointer.Id).Select(f => (Point?)f.Value).FirstOrDefault();
        _fingers[e.Pointer.Id] = now;
        if (other is { } still)
        {
            var (before, after) = (Point.Distance(was, still), Point.Distance(now, still));
            _moved += (now - was) / 2;
            ZoomBy(before > 1 ? after / before : 1, new((now.X + still.X) / 2, (now.Y + still.Y) / 2));
        }
        else
        {
            _moved += now - was;
            Settle();
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _fingers.Remove(e.Pointer.Id);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _fingers.Remove(e.Pointer.Id);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomBy(Math.Pow(1.2, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }
}
