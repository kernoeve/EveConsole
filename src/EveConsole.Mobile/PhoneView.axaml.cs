using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Converters;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace EveConsole.Mobile;

/// <summary>Whichever screen is up. ⚠️ Made anew by the phone when it likes: everything worth keeping is in <see cref="PhoneViewModel"/>.</summary>
public partial class PhoneView : UserControl
{
    /// <summary>Keeps its room when it is not shown.</summary>
    public static readonly IValueConverter Shown = new FuncValueConverter<bool, double>(yes => yes ? 1 : 0);

    private PhoneViewModel? _model;
    private TopLevel? _top;
    private IActivatableLifetime? _life;

    public PhoneView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model = DataContext as PhoneViewModel;
        _top   = TopLevel.GetTopLevel(this);
        _life  = Application.Current?.TryGetFeature<IActivatableLifetime>();
        if (_model is not null) { _model.LanguageChanged += Anew; _model.PropertyChanged += ScreenChanged; ShowScreen(); }
        if (_top is not null) _top.BackRequested += BackRequested;
        if (_life is not null) { _life.Activated += Activated; _life.Deactivated += Deactivated; }
        _model?.InFront(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_model is not null) { _model.LanguageChanged -= Anew; _model.PropertyChanged -= ScreenChanged; }
        if (_top is not null) _top.BackRequested -= BackRequested;
        if (_life is not null) { _life.Activated -= Activated; _life.Deactivated -= Deactivated; }
        base.OnDetachedFromVisualTree(e);
    }

    private void ScreenChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PhoneViewModel.Screen)) ShowScreen();
    }

    private void ShowScreen()
    {
        if (Page.Content == _model?.Screen) return;
        if (Page.Content is PageViewModel left && Scroll() is { } was) left.Offset = was.Offset.Y;
        // ⚠️ Emptied first: the next screen of the same make would be put into this one's list as it stands, scrolled down.
        Page.Content = null;
        Page.Content = _model?.Screen;
        if (_model?.Screen is PageViewModel { Offset: > 0 } page)
        {
            Page.UpdateLayout();
            Scroll()?.Offset = new(0, page.Offset);
        }
        if (_model?.Screen is WelcomeViewModel welcome) welcome.ReadClipboard = async () => _top?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
    }

    private ScrollViewer? Scroll() => Page.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "Scroll");

    /// <summary>The words are read as the screen is made, so another language needs another screen.</summary>
    private void Anew()
    {
        Page.Content = null;
        Page.UpdateLayout();
        ShowScreen();
    }

    private void BackRequested(object? sender, RoutedEventArgs e) => e.Handled = _model?.Back() == true;

    private void Activated(object? sender, ActivatedEventArgs e)
    {
        if (e is ProtocolActivatedEventArgs link) _model?.Open(link.Uri.OriginalString);
        else if (e.Kind == ActivationKind.Background) _model?.InFront(true);
    }

    private void Deactivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Background) _model?.InFront(false);
    }

    private async void PulledDown(object? sender, RefreshRequestedEventArgs e)
    {
        var done = e.GetDeferral();
        if (_model?.Screen is OverviewViewModel overview) await overview.RefreshAsync();
        else if (_model?.Screen is PageViewModel page) await page.RefreshAsync(true);
        done.Complete();
    }
}
