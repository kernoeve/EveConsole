using System.Collections.ObjectModel;
using System.Reactive.Linq;
using Avalonia.Threading;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI;

namespace EveConsole.ViewModels;

public class PriceHistorySettingsViewModel : ReactiveObject
{
    private readonly MarketHistoryService _history;
    private readonly GameData             _game;

    public ObservableCollection<PriceHistoryRegion> ConfiguredRegions { get; } = [];

    private IReadOnlyList<SdeRegionOption> _allRegions = [];
    public IReadOnlyList<SdeRegionOption> AllRegions
    {
        get => _allRegions;
        private set => this.RaiseAndSetIfChanged(ref _allRegions, value);
    }

    private SdeRegionOption? _selectedNewRegion;
    public SdeRegionOption? SelectedNewRegion
    {
        get => _selectedNewRegion;
        set => this.RaiseAndSetIfChanged(ref _selectedNewRegion, value);
    }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddCommand    { get; }
    public ReactiveCommand<PriceHistoryRegion, System.Reactive.Unit>   RemoveCommand { get; }

    public PriceHistorySettingsViewModel(MarketHistoryService history, GameData game)
    {
        _history = history;
        _game    = game;

        var canAdd = this.WhenAnyValue(x => x.SelectedNewRegion)
                         .Select(r => r is not null);
        AddCommand    = ReactiveCommand.CreateFromTask(AddRegionAsync, canAdd);
        RemoveCommand = ReactiveCommand.CreateFromTask<PriceHistoryRegion>(RemoveRegionAsync);

        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        // Both lists by the name shown, so they wait for the interface language's names first.
        await SdeNames.EnsureLoadedAsync();
        var all = (await _game.KnownSpaceRegionNamesAsync())
            .Select(r => new SdeRegionOption(r.Key, r.Value))
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCulture)
            .ToList();

        var configured = await _history.RegionsOrFirstAsync();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            AllRegions = all;
            ConfiguredRegions.Clear();
            foreach (var r in configured.OrderBy(r => r.DisplayName, StringComparer.CurrentCulture)) ConfiguredRegions.Add(r);
        });
    }

    private async Task AddRegionAsync()
    {
        if (SelectedNewRegion is null) return;
        if (ConfiguredRegions.Any(r => r.RegionId == SelectedNewRegion.RegionId)) return;

        var entry = new PriceHistoryRegion
            { RegionId = SelectedNewRegion.RegionId, RegionName = SelectedNewRegion.Name };

        await _history.AddRegionsAsync(entry);

        ConfiguredRegions.Add(entry);
    }

    private async Task RemoveRegionAsync(PriceHistoryRegion region)
    {
        await _history.RemoveRegionAsync(region.RegionId);

        ConfiguredRegions.Remove(region);
    }
}
