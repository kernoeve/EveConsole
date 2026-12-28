using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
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
    private IInputPane? _keyboard;

    public PhoneView()
    {
        InitializeComponent();
        AddHandler(ScrollViewer.ScrollChangedEvent, Scrolled);
    }

    /// <summary>A conversation stays at its end, as more is said and as the keyboard takes room, until somebody scrolls up in it.</summary>
    private void Scrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer { Name: "Scroll" } scroll || _model?.Screen is not PageViewModel { FromEnd: true } page) return;
        var isAtEnd = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 24;
        if (e.OffsetDelta.Y < 0 || isAtEnd) page.IsAtEnd = isAtEnd;
        else if (page.IsAtEnd) scroll.ScrollToEnd();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model = DataContext as PhoneViewModel;
        _top   = TopLevel.GetTopLevel(this);
        _life  = Application.Current?.TryGetFeature<IActivatableLifetime>();
        if (_model is not null) { _model.LanguageChanged += Anew; _model.PropertyChanged += ScreenChanged; ShowScreen(); }
        if (_top is not null) _top.BackRequested += BackRequested;
        _keyboard = _top?.InputPane;
        if (_keyboard is not null) { _keyboard.StateChanged += KeyboardMoved; Above(_keyboard.OccludedRect); }
        if (_life is not null) { _life.Activated += Activated; _life.Deactivated += Deactivated; }
        _model?.InFront(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_model is not null) { _model.LanguageChanged -= Anew; _model.PropertyChanged -= ScreenChanged; }
        if (_top is not null) _top.BackRequested -= BackRequested;
        if (_keyboard is not null) _keyboard.StateChanged -= KeyboardMoved;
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

    private void KeyboardMoved(object? sender, InputPaneStateEventArgs e) => Above(e.NewState == InputPaneState.Open ? e.EndRect : default);

    /// <summary>⚠️ The system lays its keyboard over the app, and over the line being written in: everything moves up above it.</summary>
    internal void Above(Rect keyboard)
    {
        var bottom = _top is not null && this.TranslatePoint(new(0, Bounds.Height), _top) is { } at ? at.Y : Bounds.Height;
        Whole.Margin = new(0, 0, 0, keyboard.Height > 0 ? Math.Max(0, bottom - keyboard.Top) : 0);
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
