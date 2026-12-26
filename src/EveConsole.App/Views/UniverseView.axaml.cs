using Avalonia.Controls;
using Avalonia.Input;
using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class UniverseView : UserControl
{
    public UniverseView() => InitializeComponent();

    /// <summary>
    /// A right-click on a system: set it as a destination in the game, make it a stop on the route, and put it, its constellation or
    /// its region on the route avoid list, or take it off — whichever it is not. A region offers the avoid list; empty map nothing.
    /// </summary>
    private void OnMapContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not MapCanvas canvas || !e.TryGetPosition(canvas, out var at)) return;
        if (canvas.NodeAt(at) is not { IsWormhole: false } node) return;

        var items = new List<Control>();
        void Add(string text, Action click)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => click();
            items.Add(item);
        }
        void Area(int id, string text, string takeOff)
        {
            if (id == 0) return;
            if (RouteAvoidList.HasArea(id)) Add(takeOff, () => RouteAvoidList.Remove(id));
            else Add(text, () => RouteAvoidList.Add(id));
        }

        if (!node.IsRegion)
        {
            DestinationMenu.AddTo(items, canvas, node.Id, node.Label);
            if ((DataContext as UniverseViewModel)?.AddRouteStop is { } addStop) Add(string.Format(MapText.RouteAddStop, node.Label), () => addStop(node));
            if (items.Count > 0) items.Add(new Separator());
            Add(string.Format(RouteAvoidList.Contains(node.Id) ? MapText.AvoidRemove : MapText.AvoidAdd, node.Label), () => RouteAvoidList.Toggle(node.Id));
            Area(node.ConstellationId, string.Format(MapText.AvoidAddConstellation, node.ConstellationLabel), string.Format(MapText.AvoidRemoveConstellation, node.ConstellationLabel));
        }
        var region = node.IsRegion ? node.Label : node.RegionLabel;
        Area(node.RegionId, string.Format(MapText.AvoidAddRegion, region), string.Format(MapText.AvoidRemoveRegion, region));
        new ContextMenu { ItemsSource = items }.Open(canvas);
        e.Handled = true;
    }
}
