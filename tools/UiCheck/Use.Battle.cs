using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  Battle Report on the world's kill: the report around it, its sides, pilots and hulls opened
//  and closed, a side moved to the other team and to a third, the third taken away again; its
//  kills going where they say; saved, reopened from the list, renamed; systems found by name and
//  by constellation, times applied; a kill pasted; a fight still going watched live.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private static async Task BattleAsync(Tool t)
    {
        var vm = (BattleReportViewModel)t.Vm;
        var opened = new List<string>();
        var nav = EntityNavigator.Instance;
        var (oldEntity, oldKill, oldItem) = (nav.OpenEntity, nav.OpenKillmail, nav.OpenItem);
        nav.OpenEntity = (k, id) => opened.Add($"{k}:{id}");
        nav.OpenKillmail = id => opened.Add($"kill:{id}");
        nav.OpenItem = id => opened.Add($"item:{id}");
        var savedBefore = vm.Saved.Select(s => s.Id).ToHashSet();
        try
        {
            await vm.OpenFromKillAsync(W.Kill.KillmailId);
            var s = vm.Selected!;
            await Ui.Expect(() => s.HasReport && !s.IsLoading, $"no report around the kill: {s.StatusText}", 30);
            Check.That(!s.IsError && s.Systems.Count == 1 && s.Kills.Any(k => k.KillMailId == W.Kill.KillmailId), $"the report around the kill: {s.StatusText}");
            Check.That(s.Teams.Count == 2 && s.TeamColumns == 2, $"{s.Teams.Count} team(s) to start with");

            await BattleRowsAsync(s);
            await BattleTeamsAsync(s);
            BattleKills(s, opened);
            await BattleSavedAsync(vm, s);
            await BattleDefineAsync(vm);
        }
        finally
        {
            (nav.OpenEntity, nav.OpenKillmail, nav.OpenItem) = (oldEntity, oldKill, oldItem);
            // What was saved here goes again.
            vm.ConfirmDelete = _ => Task.FromResult(true);
            foreach (var saved in vm.Saved.Where(x => !savedBefore.Contains(x.Id)).ToList())
                await saved.DeleteCommand.Execute().ToTask();
            vm.ConfirmDelete = null;
            foreach (var open in vm.Open.ToList()) await open.CloseCommand.Execute().ToTask();
        }
    }

    // Each team's sides, pilots and hulls, opened to what is under them and closed again.
    private static async Task BattleRowsAsync(BattleSessionViewModel s)
    {
        foreach (var team in s.Teams)
        {
            if (team.Sides.FirstOrDefault(x => x.CanExpand) is { } side)
            {
                var before = team.Sides.Count;
                team.Toggle(side);
                Check.That(side.IsExpanded && team.Sides.Count == before + side.Children.Count && side.Children.All(c => c.IsChild && c.SortName == side.SortName),
                    $"{team.Title}: the side's corporations under it");
                team.Toggle(side);
                Check.Equal(before, team.Sides.Count, $"{team.Title}: the side closed");
            }
            if (team.PilotRows.FirstOrDefault(x => x.CanExpand) is { } pilot)
            {
                var before = team.PilotRows.Count;
                team.Toggle(pilot);
                Check.That(team.PilotRows.Count > before && pilot.Children.All(c => c.SortPilot == pilot.SortPilot && c.SortDamage == pilot.SortDamage), $"{team.Title}: the pilot's hulls under them");
                team.Toggle(pilot);
                Check.Equal(before, team.PilotRows.Count, $"{team.Title}: the pilot closed");
            }
            if (team.ShipRows.FirstOrDefault(x => x.CanExpand) is { } ship)
            {
                var before = team.ShipRows.Count;
                team.Toggle(ship);
                Check.That(team.ShipRows.Count > before && ship.IsExpanded, $"{team.Title}: the hull's pilots under it");
                team.Toggle(ship);
                Check.Equal(before, team.ShipRows.Count, $"{team.Title}: the hull closed");
            }
            foreach (var x in team.Sides.Where(x => !x.CanExpand).Take(1)) team.Toggle(x);   // nothing under it: nothing happens
            Check.That(team.Sides.All(x => x.Name.Length > 0 && x.IskText.Length > 0), $"{team.Title}: a side without a name");
            Check.That(team.PilotRows.All(p => p.SortCorp is not null && p.SortAlliance is not null && p.SortIsk >= 0 && p.SortKills >= 0 && p.SortLost >= 0),
                $"{team.Title}: a pilot row's sorts");
            Check.That(team.ShipRows.All(x => x.SortName is not null && x.SortGroup is not null && x.SortPilots >= 0 && x.SortLost >= 0 && x.SortIsk >= 0 && x.SortDamage >= 0),
                $"{team.Title}: a hull row's sorts");
        }
        await Task.CompletedTask;
    }

    // A side moved across, a third team made and given a side, then taken away.
    private static async Task BattleTeamsAsync(BattleSessionViewModel s)
    {
        var side = s.Teams[0].Sides.FirstOrDefault(x => !x.IsChild && x.CanMoveRight);
        if (!Check.That(side is not null, "no side that can move to the other team")) return;
        var id = side!.SideId;
        await side.MoveRightCommand.Execute().ToTask();
        await Ui.Expect(() => s.Teams[1].Sides.Any(x => x.SideId == id) && s.Teams[0].Sides.All(x => x.SideId != id), "the side did not move to the second team", 15);

        await s.AddTeamCommand.Execute().ToTask();
        await Ui.Expect(() => s.Teams.Count == 3 && s.TeamColumns == 3, $"{s.Teams.Count} team(s) after adding one", 15);
        Check.That(s.Teams[2] is { CanRemove: true } && s.Teams[2].Sides.Count == 0, "an empty third team cannot be taken away");
        var moved = s.Teams[1].Sides.First(x => x.SideId == id);
        Check.That(moved.CanMoveLeft && moved.CanMoveRight, "a side in the middle team cannot move both ways");
        await moved.MoveRightCommand.Execute().ToTask();
        await Ui.Expect(() => s.Teams.Count == 3 && s.Teams[2].Sides.Any(x => x.SideId == id) && !s.Teams[2].CanRemove, "the side did not move to the third team", 15);
        await s.Teams[2].Sides.First(x => x.SideId == id).MoveLeftCommand.Execute().ToTask();
        await Ui.Expect(() => s.Teams.Count == 3 && s.Teams[2].Sides.Count == 0 && s.Teams[2].CanRemove, "the side did not come back", 15);
        await s.Teams[2].RemoveCommand.Execute().ToTask();
        await Ui.Expect(() => s.Teams.Count == 2, $"{s.Teams.Count} team(s) after taking the third away", 15);
        Check.That(s.Definition() is { TeamCount: 2 } d && d.Moves.ContainsKey(id), "the move is not in what is saved");
    }

    // Each kill: its killmail, its victim and who made the final blow.
    private static void BattleKills(BattleSessionViewModel s, List<string> opened)
    {
        foreach (var kill in s.Kills.Take(3))
        {
            opened.Clear();
            kill.Open();
            kill.OpenVictim();
            kill.OpenFinalBlow();
            Check.That(opened.Count == 3 && opened[0] == $"kill:{kill.KillMailId}", $"a kill's links: {string.Join(", ", opened)}");
            Check.That(kill.Time.Length > 0 && kill.ValueText.Length > 0 && kill.TeamName.Length > 0 && kill.Value >= 0 && kill.TimeRaw != default,
                $"kill {kill.KillMailId}'s columns");
        }
        foreach (var team in s.Teams)
        {
            opened.Clear();
            foreach (var side in team.Sides.Take(1)) side.OpenDetails();
            foreach (var p in team.PilotRows.Take(1)) p.Open();
            Check.That(opened.Count == Math.Min(1, team.Sides.Count) + Math.Min(1, team.PilotRows.Count), $"{team.Title}: a side or pilot went nowhere: {string.Join(", ", opened)}");
        }
    }

    // Saved, listed, renamed, opened again from the list, the open one gone to rather than copied.
    private static async Task BattleSavedAsync(BattleReportViewModel vm, BattleSessionViewModel s)
    {
        await s.SaveCommand.Execute().ToTask();
        Check.That(s.IsSaved && vm.Saved.Any(x => x.Id == s.SavedId), "saving did not list it");
        s.Name = "Harness battle";
        await Ui.Expect(() => vm.Saved.Any(x => x.Id == s.SavedId && x.Name == "Harness battle"), "a name typed was not kept", 10);
        var saved = vm.Saved.First(x => x.Id == s.SavedId);
        Check.That(saved.Summary.Length > 0, "a saved battle without a summary");
        var count = vm.Open.Count;
        await saved.OpenCommand.Execute().ToTask();
        Check.That(vm.Open.Count == count && vm.Selected == s, "opening a battle already open made a second copy");

        // Closed, then opened from the list: the same systems, the same teams.
        await s.CloseCommand.Execute().ToTask();
        await saved.OpenCommand.Execute().ToTask();
        var again = vm.Selected!;
        await Ui.Expect(() => again.HasReport && !again.IsLoading, $"the saved battle did not open: {again.StatusText}", 30);
        Check.That(again.Name == "Harness battle" && again.SavedId == saved.Id && again.Systems.Count == 1 && again.Teams.Count == 2, "the saved battle opened differently");
    }

    // A new battle: systems found by name and by constellation, the times applied, a kill pasted.
    private static async Task BattleDefineAsync(BattleReportViewModel vm)
    {
        await vm.NewCommand.Execute().ToTask();
        var s = vm.Selected!;
        s.SearchText = "Sys-";
        await Ui.Expect(() => s.ShowResults && s.SearchResults.Count > 0, "no system found by name", 10);
        var con = s.SearchResults.FirstOrDefault(r => r.IsConstellation);
        var one = s.SearchResults.First(r => !r.IsConstellation);
        s.PickedResult = one;
        await Ui.Expect(() => s.Systems.Count == 1 && s.SearchText == "", "a system picked was not added", 5);
        if (con is not null)
        {
            s.PickedResult = con;
            await Ui.Expect(() => s.Systems.Count >= 1 && s.Systems.Select(x => x.SystemId).Distinct().Count() == s.Systems.Count,
                "a constellation added a system twice", 5);
        }
        s.SearchText = "x";
        await Ui.Expect(() => !s.ShowResults, "one letter still searched", 5);

        s.FromText = "2026-01-02 03:04";
        s.ToText = "";
        s.ApplyTimesCommand.Execute().Subscribe();
        Check.That(s.Systems.All(x => x.FromText == "2026-01-02 03:04" && x.ToText == ""), "the times were not applied to every system");

        s.KillText = "not a kill";
        await s.FromKillCommand.Execute().ToTask();
        Check.That(s.IsError && s.StatusText == BattleText.KillNotRead, $"a paste that is not a kill: {s.StatusText}");
        s.KillText = $"https://example.invalid/kill/{W.Kill.KillmailId}/";
        await s.FromKillCommand.Execute().ToTask();
        await Ui.Expect(() => s.HasReport && !s.IsLoading && s.Kills.Any(k => k.KillMailId == W.Kill.KillmailId) && s.KillText == "", $"a pasted kill link: {s.StatusText}", 30);
        s.KillText = "999999999";
        await s.FromKillCommand.Execute().ToTask();
        Check.That(s.IsError && s.StatusText == string.Format(BattleText.KillNotHeld, 999999999), $"a kill not held: {s.StatusText}");

        // A fight still going, watched: the live loop reads, and stops when asked.
        s.ToText = "";
        s.ApplyTimesCommand.Execute().Subscribe();
        foreach (var row in s.Systems) row.FromText = DateTimeOffset.UtcNow.AddMinutes(-30).UtcDateTime.ToString("yyyy-MM-dd HH:mm");
        s.WatchLive = true;
        await s.RunCommand.Execute().ToTask();
        await Ui.Expect(() => s.HasReport && s.IsLive && s.CanWatchLive, $"a fight still going is not watched: {s.StatusText}", 30);
        await Task.Delay(BattleSessionViewModel.LivePollInterval + TimeSpan.FromSeconds(1));
        var failedText = BattleText.LiveReadFailed.Split("{0}")[0];
        Check.That(failedText.Length == 0 || !s.StatusText.Contains(failedText, StringComparison.Ordinal), $"the live read failed: {s.StatusText}");
        s.WatchLive = false;
        Check.That(!s.IsLive, "watching did not stop");
        s.WatchLive = true;
        Check.That(s.IsLive, "watching did not start again");
        s.WatchLive = false;
    }
}
