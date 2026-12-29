using System.Reactive;
using Avalonia;
using Avalonia.Controls;
using EveConsole.Services.Fitting;
using Avalonia.Input;
using Avalonia.Input.Platform;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.ViewModels;
using ReactiveUI.Reactive;
using EveConsole.Services;

namespace EveConsole.Views;

public partial class FittingView : UserControl
{
    private readonly List<IDisposable> _handlers = [];

    public FittingView()
    {
        InitializeComponent();
        SplitDropZone.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = InProcessDrag.Get<FitTabViewModel>(e, FitPaneView.TabFormat) is not null ? DragDropEffects.Move : DragDropEffects.None);
        SplitDropZone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (Vm is { } vm && InProcessDrag.Get<FitTabViewModel>(e, FitPaneView.TabFormat) is { } tab) vm.MoveTab(tab, vm.RightPane);
            e.Handled = true;
        });
    }

    private FittingViewModel? Vm => DataContext as FittingViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Vm is not { } vm) return;
        _ = vm.EnsureLoadedAsync();
        _handlers.Add(vm.WhenAnyValue(x => x.IsSplit).Subscribe(split =>
            Sides.ColumnDefinitions[1].Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0)));

        // The dialogs the view model asks for, owned by whichever window this view is in —
        // the main window, or its own after being detached.
        _handlers.Add(vm.AskEft.RegisterHandler(async ctx =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            ctx.SetOutput(owner is null ? null : await new EftPasteDialog().ShowDialog<string?>(owner));
        }));
        _handlers.Add(vm.ShowSkills.RegisterHandler(ctx =>
        {
            // Beside the fit rather than over it: what it says is worth having open while changing it.
            var window = new SkillsNeededWindow { DataContext = ctx.Input };
            if (TopLevel.GetTopLevel(this) is Window owner) window.Show(owner);
            ctx.SetOutput(Unit.Default);
        }));
        _handlers.Add(vm.CopyText.RegisterHandler(async ctx =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(ctx.Input);
            ctx.SetOutput(Unit.Default);
        }));
        _handlers.Add(vm.AskSave.RegisterHandler(async ctx =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            ctx.SetOutput(owner is null ? null : await new SaveFitDialog(ctx.Input).ShowDialog<SaveChoice?>(owner));
        }));
        _handlers.Add(vm.PickFit.RegisterHandler(async ctx =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var result = owner is null ? null : await new FitSelectorWindow(ctx.Input).ShowDialog<FitSelectorResult?>(owner);
            ctx.SetOutput(result?.Entry);
        }));
        _handlers.Add(vm.PickShip.RegisterHandler(async ctx =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            ctx.SetOutput(owner is null ? null : await new ExistingShipsWindow(ctx.Input).ShowDialog<EveConsole.Services.Fitting.ExistingShip?>(owner));
        }));
        _handlers.Add(vm.AskConfirm.RegisterHandler(async ctx =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            ctx.SetOutput(owner is not null && await new ConfirmDialog(ctx.Input, title: FittingText.TitleOverwriteFit).ShowDialog<bool>(owner));
        }));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var h in _handlers) h.Dispose();
        _handlers.Clear();
    }

    /// <summary>The hull box with no hulls to offer means the game data is not loaded: try again.</summary>
    private void OnHullPickerFocused(object? sender, FocusChangedEventArgs e)
    {
        if (Vm is { IsReady: false } vm) _ = vm.EnsureLoadedAsync();
    }

    /// <summary>A hull chosen under New fit starts a fit on it; the box empties for the next one.</summary>
    private void OnHullPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (Vm is not { } vm || HullPicker.SelectedItem is not CatalogEntry hull) return;
        _ = vm.NewFitAsync(hull);
        OnUi.Post(() => { HullPicker.SelectedItem = null; HullPicker.Text = ""; });
    }

    /// <summary>Double-clicking an item adds it. In the tree, double-clicking a group only opens it.</summary>
    private void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is { } vm && (e.Source as Control)?.DataContext is CatalogEntry entry) _ = vm.AddAsync(entry);
    }

    // ── Dragging an item onto the fit ──

    /// <summary>The drag-and-drop format carrying an item from the finder, within this app only.</summary>
    public static readonly DataFormat<string> ItemFormat = InProcessDrag.Format("EveConsole.FitItem");

    private (CatalogEntry Entry, PointerPressedEventArgs Press)? _pressedEntry;
    private Point _pressedAt;

    private void OnEntryPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: CatalogEntry entry } c || !e.GetCurrentPoint(c).Properties.IsLeftButtonPressed) return;
        _pressedEntry = (entry, e);
        _pressedAt    = e.GetPosition(this);
    }

    private void OnEntryReleased(object? sender, PointerReleasedEventArgs e) => _pressedEntry = null;

    /// <summary>Past a few pixels with the button held, the item is dragged; the fit's slots take it.</summary>
    private async void OnEntryMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedEntry is not var (entry, press)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _pressedEntry = null; return; }
        var d = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
        _pressedEntry = null;
        await InProcessDrag.RunAsync(press, ItemFormat, entry, DragDropEffects.Copy);
    }
}
