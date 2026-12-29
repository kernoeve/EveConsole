using System.Net;
using System.Reflection;
using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using ReactiveUI.Avalonia.Reactive;
using ReactiveUI.Primitives.Reactive.Concurrency;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tools.ClientLayoutCheck;

/// <summary>The headless Avalonia app the Client Layouts screen runs on.</summary>
public static class LayoutsHeadless
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .UseReactiveUI(_ => { })
            // ⚠️ By hand: the checks before this one started ReactiveUI with no window, and it takes no scheduler after that.
            .AfterSetup(_ => ReactiveUI.Reactive.RxSchedulers.MainThreadScheduler = AvaloniaScheduler.Instance);
}

/// <summary>
/// The Client Layouts screen as it is used, on two made-up monitors and a throwaway database:
/// layouts made, copied, named, edited piece by piece, undone, exported and imported; a monitor
/// given a layout and characters, applied; profiles; another desktop renamed and taken over.
/// What each step saves is read back from the database.
/// </summary>
internal static class ClientLayoutScreen
{
    private static Action<bool, string> _check = null!;
    private static void Check(bool ok, string what) => _check(ok, what);
    private static void Same<T>(T got, T want, string what) => _check(Equals(got, want), $"{what}: got {got}, wanted {want}");

    private static readonly DesktopMonitor Left = new("MADE-UP-LEFT", new LayoutRect(0, 0, 1920, 1080), new LayoutRect(0, 0, 1920, 1040), true);
    private static readonly DesktopMonitor Right = new("MADE-UP-RIGHT", new LayoutRect(1920, 0, 1280, 720), new LayoutRect(1920, 0, 1280, 720), false);

    public static async Task RunAsync(Action<bool, string> check)
    {
        _check = check;
        var scratch = Path.Combine(Path.GetTempPath(), $"clientlayoutcheck-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        AppConfig.UseProfile(scratch);
        DbEngine.Pin(DbBackend.Sqlite);
        SQLitePCL.Batteries_V2.Init();
        HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");
        ClientWindows.MonitorsForChecks = () => [Right, Left];

        ServiceProvider? services = null;
        try
        {
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                             .UseSqlite($"Data Source={AppConfig.GetDbPath()};Pooling=False", AppDb.KeepCollectionParameter).Options))
                await db.Database.EnsureCreatedAsync();
            var collection = new ServiceCollection();
            App.AddServices(collection);
            services = collection.BuildServiceProvider();

            var dbFactory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var store = services.GetRequiredService<ClientLayoutStore>();
            var service = services.GetRequiredService<ClientLayoutService>();
            var errors = services.GetRequiredService<AppErrorLogger>();
            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                db.Characters.AddRange(new Character { Id = 9_100_001, Name = "Pilot One" }, new Character { Id = 9_100_002, Name = "Pilot Two" });
                db.MumbleServers.Add(new MumbleServer { Id = 1, Name = "Made-up voice", Host = "voice.invalid" });
                db.ClientLayoutDevices.Add(new ClientLayoutDevice { Id = "made-up-other-desk", Name = "Old desk" });
                await db.SaveChangesAsync();
            }

            await HeadlessRun.RunAsync(typeof(LayoutsHeadless), (TimeSpan.FromMinutes(4), async () =>
            {
                try { await ScreenAsync(dbFactory, store, service, errors); }
                catch (Exception ex) { Check(false, "the client layouts screen: " + ex); }
            }));
        }
        finally
        {
            ClientWindows.MonitorsForChecks = null;
            if (services is not null) await services.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(scratch, recursive: true); }
            catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
            catch (UnauthorizedAccessException) { /* the same */ }
        }
    }

    private static async Task<bool> Until(Func<bool> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static async Task<bool> UntilAsync(Func<Task<bool>> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(50);
        }
        return true;
    }

    private static void Step(string what)
    {
        if (Environment.GetEnvironmentVariable("CLIENTLAYOUTCHECK_TRACE") == "1") Console.WriteLine($"  client layouts screen: {what}");
    }

    private static async Task<T> Read<T>(IDbContextFactory<AppDbContext> f, Func<AppDbContext, Task<T>> read)
    {
        await using var db = await f.CreateDbContextAsync();
        return await read(db);
    }

    /// <summary>The selected layout as saved, read back.</summary>
    private static async Task<LayoutArea?> Saved(IDbContextFactory<AppDbContext> f, int? id) =>
        await Read(f, async db => await db.ClientLayouts.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id) is { } row ? ClientLayoutJson.Read(row.Definition) : null);

    private static async Task ScreenAsync(IDbContextFactory<AppDbContext> f, ClientLayoutStore store, ClientLayoutService service, AppErrorLogger errors)
    {
        var vm = new ClientLayoutsViewModel(store, service, errors,
            mumbleServers: () => [new MumbleServerChoice(1, "Made-up voice")],
            tools: () => [new ToolChoice("overview", "Overview"), new ToolChoice("market", "Market"), new ToolChoice("intel", "Intel"), new ToolChoice(PanelControls.WebPageTool, "Web Page")],
            groupRooms: () => [new PanelRoomChoice("room-1", "Made-up room")]);

        // ---- Opening: this desktop, its monitors, the first profile, no layouts ----
        Step("open");
        vm.AutoRefreshEnabled = true;
        Check(await Until(() => vm.PreviewChoices.Count == 2 && vm.Pending.Length > 0), "layouts screen: opened");
        var leftLabel = string.Format(ClientLayoutsText.MonitorPrimary, string.Format(ClientLayoutsText.MonitorLabel, 1, 1920, 1080));
        var rightLabel = string.Format(ClientLayoutsText.MonitorLabel, 2, 1280, 720);
        Same(vm.DeviceName, Environment.MachineName, "layouts screen: this desktop goes by the machine's name");
        Check(vm.Profiles.Select(p => p.Name).SequenceEqual([ClientLayoutsText.ProfileFirstName]) && vm.SelectedProfile?.Name == ClientLayoutsText.ProfileFirstName,
            "layouts screen: one profile, made on first use");
        Check(vm.HasOtherDevices && vm.OtherDevices.Single().Name == "Old desk", "layouts screen: the other desktop sharing the database");
        Check(vm.HasMonitor && vm.MonitorTitle == leftLabel && vm.MonitorLayout == vm.NoLayout && !vm.HasNoCells, "layouts screen: the primary monitor first, numbered left to right, with no layout");
        Check(vm.MapItems.Select(m => m.Label).SequenceEqual([leftLabel, rightLabel]), "layouts screen: both monitors on the map");
        Check(vm.PreviewOn?.Label == leftLabel && vm.PreviewSpace == Left.Work, "layouts screen: layouts drawn on the primary monitor's work area");
        Same(vm.Pending, ClientLayoutsText.PendingNone, "layouts screen: nothing waiting to apply");
        Check(!vm.HasLayout && vm.Layouts.Count == 0 && vm.LayoutChoices.SequenceEqual([vm.NoLayout]), "layouts screen: no layouts yet");
        vm.PreviewOn = vm.PreviewChoices[1];
        Check(vm.PreviewSpace == Right.Work, "layouts screen: drawn on the other monitor");
        vm.PreviewOn = null;
        Check(vm.PreviewSpace == Right.Work, "layouts screen: a list being refilled changes nothing");

        // ---- Layouts: new, a second with its own name, a copy, deleted ----
        Step("layouts");
        await vm.NewLayoutCommand.Execute().ToTask();
        await vm.NewLayoutCommand.Execute().ToTask();
        Check(vm.Layouts.Select(l => l.Name).SequenceEqual([ClientLayoutsText.NewLayoutName, ClientLayoutsText.NewLayoutName + " (2)"])
              && vm.SelectedLayout == vm.Layouts[1] && vm.HasLayout, "layouts: a second new one gets a name of its own, and is selected");
        await vm.DuplicateLayoutCommand.Execute().ToTask();
        var copyName = string.Format(ClientLayoutsText.CopyOfName, ClientLayoutsText.NewLayoutName + " (2)");
        Check(vm.SelectedLayout?.Name == copyName && vm.LayoutChoices.Count == 4, "layouts: copied, and offered to the monitors");
        await vm.DeleteLayoutCommand.Execute().ToTask();
        await vm.DeleteLayoutCommand.Execute().ToTask();
        Check(vm.Layouts.Count == 1 && vm.SelectedLayout == vm.Layouts[0] && vm.Status == "", "layouts: deleted, the next selected");
        Same(await Read(f, db => db.ClientLayouts.CountAsync()), 1, "layouts: deleted from the database too");

        // ---- The layout built on its canvas: a bar, controls, a grid of two clients ----
        Step("build");
        var row = vm.SelectedLayout!;
        var root = row.Root;
        // As the canvas builds it: the monitor holds one panel; everything else is inside it, and a grid's cells are panels.
        var middle = ClientLayoutEditing.InsideOf(root);
        var bar = ClientLayoutEditing.Dock(middle, DockEdge.Top, 40, "Bar");
        var worklist = ClientLayoutEditing.DockControl(middle, PanelControlKind.Worklist, DockEdge.Left);
        var intel = ClientLayoutEditing.DockControl(middle, PanelControlKind.Intel, DockEdge.Left);
        var menu = ClientLayoutEditing.DockControl(middle, PanelControlKind.Menu, DockEdge.Right);
        var container = ClientLayoutEditing.DockControl(middle, PanelControlKind.ToolContainer, DockEdge.Right);
        var room = ClientLayoutEditing.DockControl(middle, PanelControlKind.GroupChatRoom, DockEdge.Bottom);
        var voice = ClientLayoutEditing.DockControl(middle, PanelControlKind.Mumble, DockEdge.Bottom);
        middle.Content = AreaContent.Grid;
        middle.Grid = LayoutGrid.Equal(2, 1);
        foreach (var cell in middle.Grid.Cells) ClientLayoutEditing.InsideOf(cell).Content = AreaContent.Client;
        Same(ClientLayoutJson.Write(ClientLayoutJson.Read(ClientLayoutJson.Write(root))), ClientLayoutJson.Write(root), "build: a layout by today's rules, read back as written");
        vm.LayoutEdited.Invoke("");
        Check(await Until(() => vm.Outline.Count == 1) && vm.CanUndo, "build: the edit shown in the outline, and can be undone");
        Check(await UntilAsync(async () => (await Saved(f, row.Id))?.Inside?.Docked.Count == 7), "build: saved as edited");

        // ---- The monitor given the layout, and its two clients characters ----
        Step("monitor");
        vm.MonitorLayout = row;
        Check(await Until(() => vm.Cells.Count == 2), "monitor: the layout's two clients listed");
        Check(vm.Cells.All(c => c.Candidates.SequenceEqual(["Pilot One", "Pilot Two"])), "monitor: the app's characters offered");
        // ⚠️ The pending line follows the clients list, not with it: on a slow runner it was read too soon.
        await Until(() => vm.Pending == string.Format(ClientLayoutsText.PendingSome, "1"));
        Same(vm.Pending, string.Format(ClientLayoutsText.PendingSome, "1"), "monitor: monitor 1 waits for Apply");
        var first = vm.Cells[0];
        first.NewName = "  ";
        await first.AddCommand.Execute().ToTask();
        first.NewName = "Pilot One";
        await first.AddCommand.Execute().ToTask();
        Check(await Until(() => vm.Cells.Count == 2 && vm.Cells[0].Characters.Select(c => c.Name).SequenceEqual(["Pilot One"])),
            "monitor: a character put in the first client; a blank name is nothing");
        Same(await Read(f, db => db.ClientLayoutCharacters.CountAsync(c => c.CharacterName == "Pilot One")), 1, "monitor: the character saved");
        await vm.Cells[0].Characters[0].RemoveCommand.Execute().ToTask();
        Check(await Until(() => vm.Cells[0].Characters.Count == 0), "monitor: and taken out again");
        Same(await Read(f, db => db.ClientLayoutCharacters.CountAsync()), 0, "monitor: taken out of the database");
        var sizeBefore = vm.Cells[0].Size;
        vm.MonitorFull = true;
        // ⚠️ Only where the desktop lets a layout cover its taskbar (TaskbarCover, by XDG_CURRENT_DESKTOP on Linux): a
        // CI runner has no desktop at all, and there the setting is kept but the clients keep to the work area.
        if (ClientLayoutsViewModel.CanCoverTaskbar)
            Check(await Until(() => vm.Cells.Count == 2 && vm.Cells[0].Size != sizeBefore), "monitor: full monitor gives the clients the taskbar's space");
        else
        {
            await Task.Delay(300);
            Check(!vm.MonitorFull && vm.Cells.Count == 2 && vm.Cells[0].Size == sizeBefore,
                "monitor: on a desktop that can't cover its taskbar, full monitor reads off and the clients keep the work area");
        }
        vm.MonitorPanelStart = vm.PanelStarts.Single(p => p.Value == PanelStart.WithEve);
        Check(await UntilAsync(() => Read(f, db => db.ClientLayoutMonitors.AnyAsync(m => m.HardwareKey == Left.Key && m.FullMonitor && m.PanelStart == nameof(PanelStart.WithEve)))),
            "monitor: full and panels-with-EVE saved");

        // The other monitor, picked on the map, has no layout.
        vm.PickMonitor.Invoke(Right.Key);
        Check(vm.MonitorTitle == rightLabel && vm.MonitorLayout == vm.NoLayout && vm.Cells.Count == 0 && vm.MapItems.Single(m => m.Selected).Key == Right.Key,
            "monitor: the other monitor picked on the map");
        vm.PickMonitor.Invoke(Left.Key);

        // ---- Apply ----
        Step("apply");
        await vm.ApplyCommand.Execute().ToTask();
        Check(vm.Status == string.Format(ClientLayoutsText.StatusApplied, "1") && vm.Pending == ClientLayoutsText.PendingNone
              && vm.ProfileInUse == string.Format(ClientLayoutsText.ProfileInUse, ClientLayoutsText.ProfileFirstName), $"apply: monitor 1 applied ({vm.Status})");
        await vm.DeleteLayoutCommand.Execute().ToTask();
        Check(vm.Status == ClientLayoutsText.StatusLayoutInUse && vm.Layouts.Count == 1, "apply: a layout a monitor uses can't be deleted");

        // ---- Picking things on the canvas ----
        Step("select");
        vm.SelectedId = bar.Id;
        Check(vm.HasNamed && vm.HasSize && vm.HasLook && vm.HasPadding && !vm.HasControl && !vm.HasGrid && vm.SizeLabel == ClientLayoutsText.LabelHeight
              && vm.SelectedName == "Bar" && vm.SelectedSize == 40, "select: a panel docked at the top: its name, height, look and padding");
        Check(vm.HasDock && vm.SelectedDock?.Place == DockPlace.Top && vm.DockChoices.Count >= 4, "select: where it can go");
        Check(vm.OutlineSelected?.Id == bar.Id, "select: its line in the outline");
        Check(vm.HasDockOrder && vm.DockOrder.Count == 7 && vm.DockOrder[0].IsSelected && vm.DockOrder[0].Name == "Bar"
              && vm.DockOrder[1].Name == ClientLayoutsText.ItemWorklist, "select: the dock order, first docked first");

        vm.SelectedName = "Top bar";
        vm.SelectedSize = 0;
        Check(bar.Name == "Top bar" && bar.Size == 1, "select: typing goes straight into the panel, a size at least one");
        vm.SelectedSize = 60;
        Check(await UntilAsync(async () => (await Saved(f, row.Id))?.Inside?.Docked[0] is { Name: "Top bar", Size: 60 }), "select: saved once the typing stops");

        vm.SelectedColor = Color.Parse("#336699");
        vm.SelectedStyle = vm.StyleChoices.Single(s => s.Style == PanelStyle.Raised);
        vm.PaddingLeft = 6;
        vm.PaddingTop = -3;
        Check(bar.Look is { Color: "#336699", Style: nameof(PanelStyle.Raised), Padding: { Left: 6, Top: 0 } }, "select: colour, edge and padding go into its look");
        await vm.ResetColorCommand.Execute().ToTask();
        Check(bar.Look?.Color is null && vm.SelectedColor == ClientPanelSurface.ThemeGround(null), "select: the colour reset to the theme's");
        vm.PaddingLeft = null;
        Check(bar.Look?.Padding is null, "select: padding back to none is not kept");

        // Moved to the bottom, then the dock order dragged.
        vm.SelectedDock = vm.DockChoices.Single(c => c.Place == DockPlace.Bottom);
        Check(bar.Edge == DockEdge.Bottom && vm.SelectedId == bar.Id && vm.SizeLabel == ClientLayoutsText.LabelHeight, "select: redocked at the bottom");
        vm.MoveDockOrder(0, 0);
        vm.MoveDockOrder(0, 99);
        vm.MoveDockOrder(0, 1);
        Check(middle.Docked[1] == bar && vm.DockOrder[1].Panel == bar, "select: dragged one place on in the dock order");
        vm.DockOrderDropped();
        vm.DockOrderDropped();

        // ---- Each control's own choices ----
        Step("controls");
        vm.SelectedId = worklist.Id;
        Check(vm.IsWorklistControl && vm.HasControl && !vm.HasNamed && vm.SelectedWorklistMode?.Mode == WorklistControlMode.List, "controls: a worklist, as a list");
        vm.SelectedWorklistMode = vm.WorklistModes.Single(m => m.Mode == WorklistControlMode.SingleLine);
        Same(worklist.Options?.WorklistMode, nameof(WorklistControlMode.SingleLine), "controls: the worklist on one line");

        vm.SelectedId = intel.Id;
        Check(vm.IsIntelControl && vm.SelectedIntelRange?.Jumps == PanelControls.DefaultIntelRange, "controls: intel, at its default range");
        vm.SelectedIntelMode = vm.IntelModes.Single(m => m.Mode == IntelControlMode.SingleLine);
        vm.SelectedIntelRange = vm.IntelRangeChoices.First(r => r.Jumps != PanelControls.DefaultIntelRange);
        Check(intel.Options is { IntelMode: nameof(IntelControlMode.SingleLine), IntelMaxJumps: not null }, "controls: intel on one line, a range of its own");
        vm.SelectedIntelRange = vm.IntelRangeChoices.Single(r => r.Jumps == PanelControls.DefaultIntelRange);
        Check(intel.Options?.IntelMaxJumps is null, "controls: the default range is kept as nothing");

        vm.SelectedId = container.Id;
        Check(vm.IsToolContainer && vm.SelectedContainerMode?.Tabs == PanelControls.HoldsTabs(null) && vm.ToolChoices.Count == 4 && vm.CanAddTool,
            "controls: a tool container, every tool offered");
        vm.SelectedName = "Made-up tabs";
        vm.SelectedContainerMode = vm.ContainerModes.Single(m => m.Tabs);
        vm.ToolToAdd = vm.ToolChoices.Single(t => t.Id == "overview");
        await vm.AddToolCommand.Execute().ToTask();
        vm.ToolToAdd = vm.ToolChoices.Single(t => t.Id == "market");
        await vm.AddToolCommand.Execute().ToTask();
        Check(vm.ContainerTools.Select(t => t.Label).SequenceEqual(["Overview", "Market"]) && vm.ToolChoices.Select(t => t.Id).SequenceEqual(["intel", PanelControls.WebPageTool])
              && vm.ContainerTools.All(t => t.CanClose && t.HoldsTabs) && vm.SelectedContainerTool?.Label == "Market",
            "controls: two tabs added, each once, closable, the new one picked");
        Check(vm.SelectedToolHasNoSettings && vm.SelectedToolTitle == string.Format(ClientLayoutsText.LabelToolSettings, "Market"), "controls: the market has nothing to set");
        vm.SelectedContainerTool = vm.ContainerTools[0];
        Check(vm.SelectedToolIsOverview && vm.OverviewLayouts.Count > 0, "controls: the overview's saved layouts offered");
        vm.ContainerTools[1].CanClose = false;
        Check(container.Options?.ContainerTools?[1].CanClose == false, "controls: a tab made unclosable");
        // Web pages: any number of them, each with its own address and name.
        foreach (var address in (string[])["example.invalid/map", "https://www.example.invalid/two"])
        {
            vm.ToolToAdd = vm.ToolChoices.Single(t => t.Id == PanelControls.WebPageTool);
            await vm.AddToolCommand.Execute().ToTask();
            Check(vm.SelectedToolIsPage && !vm.SelectedToolHasNoSettings && vm.PageAddress == "" && vm.PageName == "", "controls: a web page added, with nothing set");
            vm.PageAddress = "no address";
            Check(vm.PageAddressIsWrong && vm.SelectedContainerTool?.Tool.Address is null, "controls: what is no address isn't taken");
            vm.PageAddress = address;
        }
        Check(!vm.PageAddressIsWrong && vm.PageAddress == "https://www.example.invalid/two" && vm.SelectedContainerTool?.Label == "example.invalid", "controls: a page is called by its site");
        vm.PageName = " Second ";
        vm.SelectedContainerTool = vm.ContainerTools[2];
        Check(vm.PageAddress == "https://example.invalid/map" && vm.PageName == "" && vm.ContainerTools[3].Label == "Second"
              && container.Options?.ContainerTools is [_, _, { Address: "https://example.invalid/map", Name: null }, { Address: "https://www.example.invalid/two", Name: "Second" }],
            "controls: two web pages, each its own");
        await vm.ContainerTools[3].RemoveCommand.Execute().ToTask();
        await vm.ContainerTools[2].RemoveCommand.Execute().ToTask();

        vm.ContainerSplit = true;
        Check(container.Options?.ContainerSplit == true, "controls: split");

        vm.SelectedId = menu.Id;
        var target = vm.MenuTargets.SingleOrDefault(t => t.Value == container.Id);
        Check(vm.IsMenuControl && vm.MenuTargets.Count == 3 && target?.Label == string.Format(ClientLayoutsText.MenuTargetContainer, row.Name, "Made-up tabs"),
            "controls: a menu can open tools in the container of tabs, by its name");
        vm.SelectedMenuTarget = target;
        Same(menu.Options?.MenuTarget, container.Id, "controls: the menu opens tools there");

        vm.SelectedId = container.Id;
        await vm.ContainerTools[1].RemoveCommand.Execute().ToTask();
        vm.SelectedContainerMode = vm.ContainerModes.Single(m => !m.Tabs);
        Check(container.Options?.ContainerTools is [{ ToolId: "overview", CanClose: false }] && !vm.CanAddTool, "controls: one tool, which can't be closed, and no more added");

        vm.SelectedId = menu.Id;
        Check(vm.SelectedMenuTarget?.Label == ClientLayoutsText.MenuTargetGone, "controls: a menu whose container holds no tabs any more says so");

        vm.SelectedId = room.Id;
        Check(vm.IsGroupChatRoom && vm.GroupRooms.Count == 1 && vm.SelectedGroupRoom is null, "controls: a chat room control, no room yet");
        vm.SelectedGroupRoom = vm.GroupRooms[0];
        Same(room.Options?.GroupChatRoom, "room-1", "controls: the room chosen");
        room.Options!.GroupChatRoom = "room-gone";
        vm.SelectedId = null;
        vm.SelectedId = room.Id;
        Check(vm.SelectedGroupRoom is { Id: "room-gone" } r && r.Name == ClientLayoutsText.GroupChatRoomGone, "controls: a room no longer there stays chosen, said to be gone");

        vm.SelectedId = voice.Id;
        Check(vm.IsMumbleControl && vm.MumbleServers.Single().Name == "Made-up voice" && vm.SelectedMumbleServer is null, "controls: a Mumble control, the server offered");
        vm.SelectedMumbleServer = vm.MumbleServers[0];
        vm.SelectedMumbleMode = vm.MumbleModes.Single(m => m.Mode == MumbleControlMode.List);
        Check(voice.Options is { MumbleServerId: 1, MumbleMode: nameof(MumbleControlMode.List) }, "controls: its server and how it shows");

        // ---- The grid ----
        Step("grid");
        vm.SelectedId = middle.Id;
        Check(vm.HasGrid && vm.GridColumns == 2 && vm.GridRows == 1 && vm.HasPadding && !vm.HasLook, "grid: two columns, one row; padding but no look");
        vm.GridColumns = 3;
        vm.GridRows = 2;
        Check(middle.Grid!.Columns.Count == 3 && middle.Grid.Rows.Count == 2 && middle.Grid.Cells.Count == 6, "grid: three by two");
        vm.PaddingRight = 4;
        Check(middle.Grid.Padding?.Right == 4, "grid: padding of its own");
        vm.PaddingRight = 0;
        Check(middle.Grid.Padding is null, "grid: none kept as nothing");

        // ---- Undo, redo, delete, move ----
        Step("undo");
        Check(vm.CanUndo && !vm.CanRedo, "undo: steps to take back");
        // ⚠️ An undo puts the layout back into the same top area, with everything below it new:
        // what was held before is looked up again by its id.
        LayoutArea Inner() => ClientLayoutEditing.FindArea(root, middle.Id)!;
        LayoutGrid Grid() => Inner().Grid!;
        DockedPanel Docked(string id) => ClientLayoutEditing.FindDocked(root, id)!.Value.Panel;
        vm.Undo();
        Check(Grid().Columns.Count == 3 && Grid().Rows.Count == 1, $"undo: the rows put back ({Grid().Columns.Count} x {Grid().Rows.Count})");
        Check(vm.CanRedo, "undo: and can be redone");
        vm.Redo();
        Check(Grid().Rows.Count == 2 && !vm.CanRedo, "redo: the rows again");
        vm.Redo();
        Check(Grid().Rows.Count == 2, "redo: nothing more to redo");
        vm.SelectedId = voice.Id;
        vm.DeleteSelected();
        Check(Inner().Docked.All(p => p.Id != voice.Id) && vm.SelectedId != voice.Id, "delete: the Mumble control removed, what held it selected");
        vm.Undo();
        Check(Inner().Docked.Any(p => p.Id == voice.Id), "undo: and brought back");
        Check(await System.Reactive.Linq.Observable.FirstAsync(vm.UndoCommand.CanExecute).ToTask(), "undo: the button follows");
        vm.SelectedId = null;
        vm.DeleteSelected();

        var cellId = Grid().Cells[0].Id;
        Check(vm.CanMoveTo(intel.Id, bar.Id) && !vm.CanMoveTo(intel.Id, intel.Id) && !vm.CanMoveTo(intel.Id, null),
            "move: a control can go into a panel, not into itself, not onto the monitor");
        Check(!vm.CanMoveTo(cellId, null), "move: a grid's cell is its grid, which is no panel for the monitor");
        vm.MoveTo(intel.Id, bar.Id);
        Check(ClientLayoutEditing.FindDocked(root, intel.Id) is { } moved && ReferenceEquals(moved.Area, Docked(bar.Id).Inside) && vm.SelectedId == intel.Id,
            "move: the intel control into the bar, and selected there");
        var before = ClientLayoutJson.Write(root);
        vm.MoveTo("no-such-id", null);
        Same(ClientLayoutJson.Write(root), before, "move: something not there moves nothing");

        // The outline picks too.
        var walk = LayoutOutline.Walk(vm.Outline[0]).Select(l => l.Node).ToList();
        var line = walk.First(n => n.Id == worklist.Id);
        vm.OutlineSelected = line;
        Same(vm.SelectedId, worklist.Id, "outline: picking a line selects it");
        line.Parent!.IsExpanded = false;
        vm.LayoutEdited.Invoke("");
        await Until(() => !vm.CanRedo);

        // ---- The layout's name ----
        row.Name = "Made-up layout";
        vm.TypedLayoutName();
        Check(await UntilAsync(() => Read(f, db => db.ClientLayouts.AnyAsync(l => l.Name == "Made-up layout"))), "name: saved as typed");
        row.Name = "   ";
        vm.TypedLayoutName();
        vm.SaveLayoutName();
        Check(row.Name == ClientLayoutsText.NewLayoutName, "name: a blank name takes the default when the box is left");
        row.Name = "Made-up layout";
        vm.SaveLayoutName();

        // ---- Warnings: a bar too big for the monitor ----
        Step("warnings");
        vm.SelectedId = bar.Id;
        var noFit = string.Format(ClientLayoutsText.WarnNoFit, leftLabel);
        Check(!vm.LayoutWarnings.Contains(noFit), "warnings: the layout fits to begin with");
        vm.SelectedSize = 5000;
        Check(await Until(() => vm.LayoutWarnings.Contains(noFit) && vm.HasLayoutWarnings), "warnings: a bar too tall for the monitor, named by monitor: " + string.Join(" | ", vm.LayoutWarnings));
        Check(vm.Warnings.Contains(noFit) && vm.HasWarnings, "warnings: on the Monitors tab too: " + string.Join(" | ", vm.Warnings));
        vm.SelectedSize = 40;
        Check(await Until(() => !vm.LayoutWarnings.Contains(noFit) && !vm.Warnings.Contains(noFit)), "warnings: gone with it");

        // ---- Export and import ----
        Step("files");
        byte[] file = [];
        await vm.ExportLayoutAsync(() => Task.FromResult<Stream>(new MemoryStream()));
        var keep = new MemoryStream();
        await vm.ExportLayoutAsync(() => Task.FromResult<Stream>(keep));
        file = keep.ToArray();
        Check(vm.Status == string.Format(ClientLayoutsText.StatusLayoutExported, "Made-up layout") && file.Length > 0, "files: exported");
        Check(System.Text.Encoding.UTF8.GetString(file).Contains("voice.invalid", StringComparison.Ordinal), "files: the Mumble server named with its address, to be found again");
        await vm.ImportLayoutAsync(() => Task.FromResult<Stream>(new MemoryStream(file)));
        Check(vm.Status == string.Format(ClientLayoutsText.StatusLayoutImported, "Made-up layout (2)") && vm.SelectedLayout?.Name == "Made-up layout (2)" && vm.Layouts.Count == 2,
            "files: imported beside it, under a name of its own");
        Check(ClientLayoutEditing.Controls(vm.SelectedLayout!.Root).Any(c => c.Options?.MumbleServerId == 1), "files: the Mumble server matched by name on the way in");
        await vm.ImportLayoutAsync(() => Task.FromResult<Stream>(new MemoryStream("not a layout"u8.ToArray())));
        Same(vm.Status, ClientLayoutsText.StatusNotLayoutFile, "files: not a layout file");
        await vm.ImportLayoutAsync(() => Task.FromResult<Stream>(new MemoryStream("{\"format\":\"eveconsole-client-layout\",\"version\":999}"u8.ToArray())));
        Check(vm.Status == ClientLayoutsText.StatusLayoutFileNewer || vm.Status == ClientLayoutsText.StatusNotLayoutFile, $"files: from a newer version ({vm.Status})");
        var templates = await vm.TemplatesAsync();
        Check(templates is not null, "files: the templates read");
        if (templates is [var template, ..])
        {
            await vm.NewLayoutAsync(template);
            Check(vm.SelectedLayout?.Name.StartsWith(template.Name, StringComparison.Ordinal) == true, "files: a new layout from a template, under its name");
        }

        // ---- Profiles ----
        Step("profiles");
        await vm.NewProfileCommand.Execute().ToTask();
        Check(vm.Profiles.Count == 2 && vm.SelectedProfile?.Name == ClientLayoutsText.ProfileNewName && vm.MonitorLayout == vm.NoLayout && vm.Cells.Count == 0,
            "profiles: a new one, its monitors bare");
        Same(vm.Pending, string.Format(ClientLayoutsText.PendingSome, "1"), "profiles: switching to it would change monitor 1");
        vm.SelectedProfile!.Name = "Made-up evenings";
        vm.TypedProfileName();
        Check(await UntilAsync(() => Read(f, db => db.ClientLayoutProfiles.AnyAsync(p => p.Name == "Made-up evenings"))), "profiles: renamed as typed");
        vm.SelectedProfile.Name = " ";
        vm.TypedProfileName();
        vm.SaveProfileName();
        Check(vm.SelectedProfile.Name == ClientLayoutsText.ProfileNewName, "profiles: a blank name takes the default");
        vm.SelectedProfile = vm.Profiles.First(p => p.Name == ClientLayoutsText.ProfileFirstName);
        Check(await Until(() => vm.MonitorLayout?.Name == "Made-up layout" && vm.Cells.Count > 0), "profiles: the first again, its layout on the monitor");
        await vm.DuplicateProfileCommand.Execute().ToTask();
        Check(vm.Profiles.Count == 3 && vm.SelectedProfile?.Name == string.Format(ClientLayoutsText.CopyOfName, ClientLayoutsText.ProfileFirstName)
              && vm.MonitorLayout?.Name == "Made-up layout", "profiles: copied with its monitors");
        await vm.DeleteProfileCommand.Execute().ToTask();
        await vm.DeleteProfileCommand.Execute().ToTask();
        Check(vm.Profiles.Count == 1 && vm.Status == "", "profiles: deleted down to one");
        await vm.DeleteProfileCommand.Execute().ToTask();
        Same(vm.Status, ClientLayoutsText.StatusLastProfile, "profiles: the last one stays");

        // ---- Notices from placing clients; Apply clears them ----
        Step("notices");
        var notices = new List<PlacementNotice> { new(PlacementNoticeKind.NotFixedWindow, 1, "Pilot One"), new(PlacementNoticeKind.MovedByHand, 2, null) };
        typeof(ClientLayoutService).GetMethod("AddNotices", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, [notices]);
        Check(await Until(() => vm.HasNotices && vm.Notices.Count == 2), "notices: shown");
        Check(vm.Notices[0].EndsWith(string.Format(ClientLayoutsText.NoticeMovedByHand, ClientLayoutsText.NoticeAClient), StringComparison.Ordinal)
              && vm.Notices[1].EndsWith(string.Format(ClientLayoutsText.NoticeNotFixed, "Pilot One"), StringComparison.Ordinal), "notices: newest first, a client with no name said as such");
        await vm.ApplyCommand.Execute().ToTask();
        Check(await Until(() => !vm.HasNotices), "notices: cleared by Apply");

        // ---- This desktop: placement, its name; the other desktop renamed, then taken over ----
        Step("devices");
        vm.PlacementOn = true;
        Check(await UntilAsync(() => Read(f, db => db.ClientLayoutDevices.AnyAsync(d => d.Id == DeviceIdentity.Id && d.PlacementOn))), "devices: placement on, saved");
        vm.DeviceName = "  Made-up desk ";
        vm.TypedDeviceName();
        Check(await UntilAsync(() => Read(f, db => db.ClientLayoutDevices.AnyAsync(d => d.Name == "Made-up desk"))), "devices: this desktop renamed, trimmed");
        vm.DeviceName = "";
        vm.SaveDeviceName();
        var other = vm.OtherDevices.Single();
        other.Name = " Older desk ";
        other.SaveName();
        Check(await UntilAsync(() => Read(f, db => db.ClientLayoutDevices.AnyAsync(d => d.Id == "made-up-other-desk" && d.Name == "Older desk"))), "devices: the other renamed from here");
        other.Name = " ";
        other.SaveName();
        Check(other.TakeOverLabel == ClientLayoutsText.TakeOver, "devices: take over, not yet asked");
        await other.TakeOverCommand.Execute().ToTask();
        Check(other.Confirming && other.TakeOverLabel == ClientLayoutsText.TakeOverConfirm, "devices: the first press asks");
        var was = DeviceIdentity.Id;
        await other.TakeOverCommand.Execute().ToTask();
        Check(await Until(() => vm.DeviceName == "Older desk") && DeviceIdentity.Id == "made-up-other-desk", "devices: the second takes it over: this desktop is the other now");
        Check(!await Read(f, db => db.ClientLayoutDevices.AnyAsync(d => d.Id == was)) && !vm.HasOtherDevices, "devices: the desktop it was is forgotten");
        Check(vm.Layouts.Count >= 2, "devices: the layouts, shared, stay");

        vm.AutoRefreshEnabled = false;
        vm.AutoRefreshEnabled = true;
        Check(await Until(() => vm.Profiles.Count > 0), "reopen: read again");
        var logged = await Read(f, db => db.AppErrors.AsNoTracking().Where(e => e.Source == "ClientLayouts").Select(e => e.Message).ToListAsync());
        Check(logged.Count == 0, "nothing failed along the way: " + string.Join(" | ", logged));
    }
}
