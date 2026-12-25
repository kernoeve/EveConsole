using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The Game Log and Chat Log screens over rows put straight into the database: what each shows,
/// filtered by dates, kind, channel and words, and a filter changed while a load is still running.
/// </summary>
internal static class LogViewerChecks
{
    public static async Task RunAsync(World world)
    {
        await world.ClearAsync("GameLogEvents", "ChatMessages", "ChatLogFiles", "GameLogFiles");
        await GameLogAsync(world);
        await ChatLogAsync(world);
    }

    // Midday in UTC, so the dates are the same ones in any time zone the check runs in.
    private static string At(int day, int hour = 12) => $"2026-11-{day:00}T{hour:00}:00:00Z";

    private static async Task GameLogAsync(World world)
    {
        var file = Path.Combine(world.Scratch, "logs", "a.txt");
        await world.WithAsync(db => db.GameLogEvents.AddRange(
            new GameLogEvent { OccurredAt = At(10), Kind = "movement.jumped", CharacterName = "Pilot Kilo", FromSystem = "Sys-Alpha", ToSystem = "Sys-Bravo", SourceFile = file, LineNumber = 1, RawText = "Jumping from Sys-Alpha to Sys-Bravo" },
            new GameLogEvent { OccurredAt = At(11), Kind = "movement.undocked", CharacterId = 90_000_101, LocationName = "Yard One", ToSystem = "Sys-Bravo", SourceFile = file, LineNumber = 2 },
            new GameLogEvent { OccurredAt = At(12), Kind = "industry.units_mined", CharacterName = "Pilot Kilo", Amount = 1_500, SecondaryAmount = 40, TargetName = "Veldspar", SourceFile = file, LineNumber = 3 },
            new GameLogEvent { OccurredAt = At(13), Kind = "industry.units_mined", CharacterName = "Pilot Kilo", Amount = 900, TargetName = "Scordite", SourceFile = file, LineNumber = 4 },
            new GameLogEvent { OccurredAt = At(14), Kind = "combat.bounty", CharacterName = "Pilot Kilo", Amount = 250_000, SourceFile = file, LineNumber = 5 },
            new GameLogEvent { OccurredAt = At(15), Kind = "combat.damage_dealt", CharacterName = "Pilot Kilo", Amount = 312, SourceName = "Pilot Kilo", SourceShip = "Test Frigate",
                               TargetName = "Pirate Raider", TargetShip = "Pirate Raider", TargetCorp = "Raiders", Weapon = "Light Missile", Quality = "Hits", SourceFile = file, LineNumber = 6 },
            new GameLogEvent { OccurredAt = At(16), Kind = "unmatched", RawText = "A line no rule reads", SourceFile = file, LineNumber = 7 },
            new GameLogEvent { OccurredAt = "2026-10-01T12:00:00Z", Kind = "combat.bounty", Amount = 1, SourceFile = @"C:\logs\old.txt", LineNumber = 1 }));

        var vm = new GameLogViewerViewModel(new LogHistory(world.Db), world.Get<AppErrorLogger>());
        Check("game log: the last 90 days to start with", vm.DateFrom == DateTime.Now.AddDays(-90).ToString("yyyy-MM-dd") && vm.DateThru == "" && vm.Search == "");
        vm.DateFrom = "2026-11-01";
        vm.DateThru = "2026-12-01";
        Check("game log: November's seven", await Until(() => vm.Rows.Count == 7 && vm.StatusText != CommonText.Loading), $"{vm.Rows.Count} {vm.StatusText}");
        Equal("game log: how many, in words", Plurals.Format(DataText.ResourceManager, nameof(DataText.GameLogEntriesOther), 7), vm.StatusText);
        Check("game log: newest first", vm.Rows[0].Kind == "unmatched" && vm.Rows[^1].Kind == "movement.jumped");
        Check("game log: the kinds in the window, all first", vm.Kinds.Select(k => k.Value).SequenceEqual(["", "combat.bounty", "combat.damage_dealt", "industry.units_mined", "movement.jumped", "movement.undocked", "unmatched"])
                                                              && vm.SelectedKind.Value == "" && vm.Kinds[0].Label == DataText.GameLogAllTypes);

        GameLogRowVm Row(string kind, int skip = 0) => vm.Rows.Where(r => r.Kind == kind).Skip(skip).First();
        Equal("game log: a jump", "Sys-Alpha → Sys-Bravo", Row("movement.jumped").Summary);
        Check("game log: an undock, the pilot by id", Row("movement.undocked") is { Summary: "Yard One → Sys-Bravo", Character: "90000101" });
        Equal("game log: mined, with residue", string.Format(DataText.GameLogMinedResidue, 1_500L, "Veldspar", 40L), Row("industry.units_mined", 1).Summary);
        Equal("game log: mined", "900 × Scordite", Row("industry.units_mined").Summary);
        Check("game log: a bounty", Row("combat.bounty") is { Amount: "250,000" } r && r.Summary == string.Format(DataText.GameLogBounty, 250_000L));
        var hit = Row("combat.damage_dealt");
        Check("game log: a hit: weapon and quality, who and what", hit is { Summary: "Light Missile  Hits", Source: "Pilot Kilo (Test Frigate)", Target: "Pirate Raider", Character: "Pilot Kilo" });
        Check("game log: a hit's detail, field by field", hit.Detail.StartsWith($"{At(15)}   combat.damage_dealt", StringComparison.Ordinal)
                                                         && hit.Detail.Contains("Raiders", StringComparison.Ordinal) && hit.Detail.Contains("a.txt", StringComparison.Ordinal)
                                                         && !hit.Detail.Contains(Path.GetDirectoryName(file)!, StringComparison.Ordinal), hit.Detail);
        Check("game log: a line no rule read shows as it was", Row("unmatched") is { Summary: "A line no rule reads", Source: "", Target: "", Amount: "" });
        Check("game log: the raw line under the detail", Row("movement.jumped").Detail.EndsWith("\nJumping from Sys-Alpha to Sys-Bravo", StringComparison.Ordinal));
        Check("game log: a time shown in local time", Row("movement.jumped").Time == DateTimeOffset.Parse(At(10), System.Globalization.CultureInfo.InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));

        vm.SelectedKind = vm.Kinds.Single(k => k.Value == "industry.units_mined");
        Check("game log: one kind", await Until(() => vm.Rows.Count == 2 && vm.Rows.All(r => r.Kind == "industry.units_mined")));
        vm.SelectedKind = null!;
        Equal("game log: a list refilled is no choice", "industry.units_mined", vm.SelectedKind.Value);

        // Words, typed one after another faster than a load: the last is what is shown.
        vm.SelectedKind = vm.Kinds[0];
        vm.Search = "Kil";
        vm.Search = "Pirate";
        vm.Search = "Veldspar";
        Check("game log: the words last typed", await Until(() => vm.Rows.Count == 1 && vm.Rows[0].Kind == "industry.units_mined" && vm.StatusText != CommonText.Loading),
              $"{vm.Rows.Count} {vm.StatusText}");

        // A window the chosen kind is not in: back to every kind.
        // ⚠️ Settled before the kinds are read: this program has no UI thread, so the load the
        // cleared words start fills the list on another thread while it would be read here.
        vm.Search = "";
        Check("game log: every line in the window again", await Until(() => vm.Rows.Count == 7 && vm.StatusText != CommonText.Loading), $"{vm.Rows.Count} {vm.StatusText}");
        vm.SelectedKind = vm.Kinds.Single(k => k.Value == "unmatched");
        vm.DateThru = "2026-11-12";
        Check("game log: a kind not in the window is let go", await Until(() => vm.SelectedKind.Value == "" && vm.Rows.Count == 2), $"{vm.SelectedKind.Value} {vm.Rows.Count}");
        vm.DateFrom = "2027-01-01";
        vm.DateThru = "";
        Check("game log: nothing in the window", await Until(() => vm.Rows.Count == 0 && vm.StatusText == DataText.GameLogNoEntries), vm.StatusText);
        vm.DateFrom = "not a date";
        Check("game log: a date it cannot read is no limit", await Until(() => vm.Rows.Count == 8), $"{vm.Rows.Count}");
        vm.RefreshCommand.Execute().Subscribe();
        Check("game log: refreshed", await Until(() => vm.Rows.Count == 8 && vm.StatusText != CommonText.Loading));
        vm.Selected = vm.Rows[0];
        Check("game log: a row chosen", vm.Selected is not null);

        Equal("dates: a local date to the stored form", new DateTimeOffset(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Local)).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
              LogViewerDates.ToIso("2026-11-01"));
        Check("dates: nothing, or no date, is no limit", LogViewerDates.ToIso(" ") is null && LogViewerDates.ToIso("soon") is null);
        Equal("dates: a stored time it cannot read is shown as it is", "sometime", LogViewerDates.ToLocalDisplay("sometime"));
    }

    private static async Task ChatLogAsync(World world)
    {
        var settings = world.Get<MonitoringSettings>();
        var (wasOn, wasChannels) = (settings.ChatEnabled, settings.ChatChannels.ToList());
        try
        {
            settings.ChatEnabled = false;
            var empty = new ChatLogViewerViewModel(new LogHistory(world.Db), world.Get<AppErrorLogger>(), settings);
            Check("chat log: nothing, and the importer off", await Until(() => empty.ChannelStatus == DataText.ChatImportOff && empty.StatusText == DataText.ChatImportOff),
                  $"{empty.ChannelStatus} | {empty.StatusText}");
            settings.ChatEnabled = true;
            settings.ChatChannels = [];
            empty.RefreshCommand.Execute().Subscribe();
            Check("chat log: nothing, and no channel chosen", await Until(() => empty.ChannelStatus == DataText.ChatNoChannels));
            settings.ChatChannels = ["Fleet"];
            empty.RefreshCommand.Execute().Subscribe();
            Check("chat log: nothing imported yet", await Until(() => empty.ChannelStatus == DataText.ChatNothingImported));

            ChatMessage Msg(int day, string channel, string sender, string text, bool system = false, int line = 0) => new()
            {
                OccurredAt = At(day), ChannelName = channel, SenderName = sender, Message = text, IsSystemMessage = system,
                ListenerName = "Pilot Kilo", SourceFile = $@"C:\chat\{channel}.txt", LineNumber = line == 0 ? day : line,
            };
            await world.WithAsync(db => db.ChatMessages.AddRange(
                Msg(10, "Fleet", "Pilot Lima", "Form up at the yard"),
                Msg(11, "Fleet", "Pilot Mike", "x up for the roam"),
                Msg(12, "Fleet", "EVE System", "Channel MOTD: be nice", system: true),
                Msg(13, "Intel", "Pilot Lima", "Sys-Bravo clear"),
                Msg(20, "Fleet", "Pilot Lima", "Back home"),
                new ChatMessage { OccurredAt = "2026-10-01T12:00:00Z", ChannelName = "Old", SenderName = "Someone", Message = "long ago", SourceFile = @"C:\chat\Old.txt", LineNumber = 1 }));

            var vm = new ChatLogViewerViewModel(new LogHistory(world.Db), world.Get<AppErrorLogger>(), settings);
            vm.DateFrom = "2026-11-01";
            vm.DateThru = "2026-11-15";
            Check("chat log: the channels in the window, busiest first", await Until(() => vm.Channels.Select(c => c.Name).SequenceEqual(["Fleet", "Intel"]) && vm.ChannelStatus != CommonText.Loading),
                  string.Join(", ", vm.Channels.Select(c => c.Display)));
            Check("chat log: how many in each, and in all", vm.Channels[0] is { Count: 3, Display: "Fleet  (3)" } && vm.ChannelStatus == string.Format(DataText.ChatChannelCount, 2));
            Equal("chat log: pick a channel", DataText.ChatSelectChannel, vm.StatusText);

            vm.SelectedChannel = vm.Channels[0];
            Check("chat log: a channel's messages, newest first", await Until(() => vm.Rows.Count == 3 && vm.StatusText == string.Format(DataText.ChatMessageCount, 3)), vm.StatusText);
            Check("chat log: a message's row", vm.Rows[^1] is { Sender: "Pilot Lima", Message: "Form up at the yard", Listener: "Pilot Kilo", IsSystem: false } && vm.Rows[0].IsSystem);

            // Changed faster than a load: what is shown is what was asked for last.
            vm.HideSystemMessages = true;
            vm.Search = "roam";
            vm.Search = "Lima";
            Check("chat log: the system's lines hidden, by sender", await Until(() => vm.Rows.Count == 1 && vm.Rows[0].Sender == "Pilot Lima" && vm.StatusText != CommonText.Loading),
                  $"{vm.Rows.Count} {vm.StatusText}");
            vm.Search = "nobody said this";
            Check("chat log: no messages", await Until(() => vm.Rows.Count == 0 && vm.StatusText == DataText.ChatNoMessages));
            vm.Search = "";
            vm.HideSystemMessages = false;

            // A wider window keeps the channel chosen; one without it lets it go.
            vm.DateThru = "2026-11-30";
            Check("chat log: a wider window keeps the channel", await Until(() => vm.SelectedChannel?.Name == "Fleet" && vm.Rows.Count == 4 && vm.Channels[0].Count == 4), $"{vm.Rows.Count}");
            vm.DateFrom = "2026-11-13";
            vm.DateThru = "2026-11-14";
            Check("chat log: a window without it lets it go", await Until(() => vm.SelectedChannel is null && vm.Channels.Count == 1 && vm.StatusText == DataText.ChatSelectChannel),
                  $"{vm.SelectedChannel?.Name} {vm.StatusText}");
        }
        finally
        {
            settings.ChatEnabled = wasOn;
            settings.ChatChannels = wasChannels;
        }
    }
}
