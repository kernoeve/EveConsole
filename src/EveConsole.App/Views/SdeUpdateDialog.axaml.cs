using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;
using ReactiveUI.Reactive;

namespace EveConsole.Views;

public partial class SdeUpdateDialog : Window
{
    public SdeUpdateDialog()
    {
        InitializeComponent();

        // The question answers itself when the update is applied, or started, on another PC sharing the
        // database, or when somebody has it apply by itself: then there is nothing left to ask.
        Opened += (_, _) =>
        {
            if (DataContext is not SdeViewModel vm) return;
            var watch = vm.WhenAnyValue(x => x.UpdateAvailable, x => x.HoboIsBusy, (available, hobo) => !available && !hobo)
                .Where(nothingToAsk => nothingToAsk)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ => { if (PromptPanel.IsVisible) Close(); });
            Closed += (_, _) => watch.Dispose();
        };
    }

    private void OnUpdateNow(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SdeViewModel vm) return;

        PromptPanel.IsVisible   = false;
        ProgressPanel.IsVisible = true;

        vm.WhenAnyValue(x => x.IsBusy)
            .Skip(1)
            .Where(busy => !busy)
            .Take(1)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ =>
            {
                ProgressPanel.IsVisible = false;
                DonePanel.IsVisible     = true;
            });

        vm.RefreshSdeCommand.Execute().Subscribe();
    }

    private void OnHoboImport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SdeViewModel vm) return;

        HoboImportButton.IsVisible    = false;
        HoboProgressPanel.IsVisible   = true;

        vm.WhenAnyValue(x => x.HoboIsBusy)
            .Skip(1)
            .Where(busy => !busy)
            .Take(1)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ =>
            {
                HoboProgressPanel.IsVisible = false;
                HoboImportButton.IsVisible  = true;
            });

        vm.RefreshHoboCommand.Execute().Subscribe();
    }

    private void OnLater(object? sender, RoutedEventArgs e) => Close();
    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
