using System.Text;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Monitoring;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The chat log: its lines, and the importer over a made-up Chatlogs folder — kept only when the
/// import is on AND the channel is named, the same message heard by two pilots kept once, a file
/// cut short taking the intel read from it along, a history import.
/// </summary>
internal static class ChatLogChecks
{
    private const long Lima = 90_000_102;

    public static async Task RunAsync(World world)
    {
        Rules();
        await ImporterAsync(world);
    }

    private static void Rules()
    {
        Step = "chat logs: rules";
        Equal("a channel from a file name", "Test Intel_Channel", ChatLogRules.ChannelNameFromFile("/logs/Test Intel_Channel_20261130_201500_90000101.txt"));
        Equal("a file name with no character id", "Local", ChatLogRules.ChannelNameFromFile("Local_20261130_201500.txt"));
        Equal("a name that is not a log's", "notes", ChatLogRules.ChannelNameFromFile("notes.txt"));
        Equal("the channel id", "player_0001", ChatLogRules.TryParseChannelId("   Channel ID:      player_0001"));
        Equal("the channel name", "Test Intel", ChatLogRules.TryParseChannelName("   Channel Name:    Test Intel"));
        Equal("the listener", "Pilot Kilo", ChatLogRules.TryParseListener("   Listener:        Pilot Kilo"));
        Check("a header line is not a message", ChatLogRules.TryParseMessage("   Session started: 2026.11.30 20:15:00") is null);
        Check("a blank is not a message", ChatLogRules.TryParseMessage("") is null);

        var said = ChatLogRules.TryParseMessage("[ 2026.11.30 20:15:42 ] Pilot Kilo > Sys-Bravo Hostile One nv > gate");
        Check("a message: who and what, a '>' in it kept", said is { Sender: "Pilot Kilo", Text: "Sys-Bravo Hostile One nv > gate", IsSystem: false, SystemName: null },
              $"{said?.Sender} | {said?.Text}");
        Equal("a message's time", "2026-11-30T20:15:42Z", said?.Timestamp is { } t ? ChatLogRules.FormatTimestamp(t) : null);
        var moved = ChatLogRules.TryParseMessage("[ 2026.11.30 20:15:43 ] EVE System > Channel changed to Local : Sys-Alpha");
        Check("the system telling where the listener is", moved is { IsSystem: true, SystemName: "Sys-Alpha" }, $"{moved?.SystemName}");
        var motd = ChatLogRules.TryParseMessage("[ 2026.11.30 20:15:44 ] EVE System > Welcome to the channel");
        Check("a system message saying nothing of where", motd is { IsSystem: true, SystemName: null });
    }

    private static async Task ImporterAsync(World world)
    {
        Step = "chat logs: importer";
        var settings = world.Get<MonitoringSettings>();
        var importer = world.Get<ChatLogImportService>();
        var logs = Path.Combine(MonitoringSettings.LogsFolderForChecks!, "Chatlogs");
        Directory.CreateDirectory(logs);
        Equal("the made-up chat folder found as this computer's own", logs, MonitoringSettings.DefaultChatLogDirectory());
        settings.ChatDirectories = [];
        settings.ScanSeconds = 2;
        settings.ChatChannels = [];
        settings.ChatEnabled = false;

        var statuses = new List<string>();
        importer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatLogImportService.StatusText)) lock (statuses) statuses.Add(importer.StatusText);
        };
        bool Said(string status) { lock (statuses) return statuses.Contains(status) || importer.StatusText == status; }
        string AllSaid() { lock (statuses) return string.Join(" | ", statuses.Distinct()); }

        var tails = new List<int>();
        importer.AfterTail = (stored, _) => { lock (tails) tails.Add(stored); return Task.CompletedTask; };
        var histories = new List<int>();
        importer.AfterHistoryImport = n => { lock (histories) histories.Add(n); };

        // Kilo and Lima both in the intel channel, so the same lines twice; Local and a private
        // conversation beside them, never named.
        var now = DateTime.UtcNow;
        var kilo = Path.Combine(logs, $"Test Intel_{now:yyyyMMdd}_{now:HHmmss}_{GameLogChecks.Kilo}.txt");
        var lima = Path.Combine(logs, $"Test Intel_{now:yyyyMMdd}_{now.AddSeconds(5):HHmmss}_{Lima}.txt");
        var local = Path.Combine(logs, $"Local_{now:yyyyMMdd}_{now:HHmmss}_{GameLogChecks.Kilo}.txt");
        var dm = Path.Combine(logs, $"Private Chat (2)_{now:yyyyMMdd}_{now:HHmmss}_{GameLogChecks.Kilo}.txt");
        await WriteAsync(kilo, Header("player_0001", "Test Intel", "Pilot Kilo"),
            "[ 2026.11.30 20:15:42 ] Pilot Mike > Sys-Bravo Hostile One",
            "[ 2026.11.30 20:15:50 ] Pilot November > Sys-Bravo clr");
        await WriteAsync(local, Header("local", "Local", "Pilot Kilo"), "[ 2026.11.30 20:15:42 ] EVE System > Channel changed to Local : Sys-Alpha");
        await WriteAsync(dm, Header("private", "Private Chat (2)", "Pilot Kilo"), "[ 2026.11.30 20:15:42 ] Pilot Oscar > a word in private");

        // Off: nothing at all.
        importer.Start();
        Check("off, it says so", await Until(() => Said(SettingsText.ChatLogStatusDisabled), 8), AllSaid());
        Equal("off, nothing estimated", 0, importer.EstimateHistoryFiles(30));

        // On, but no channel named: still nothing.
        settings.ChatEnabled = true;
        Check("on with no channel named, it says so", await Until(() => Said(SettingsText.ChatLogStatusNoChannels), 8), AllSaid());
        await importer.ImportHistoryAsync(30);
        Equal("a history import with no channel named", SettingsText.ChatLogSelectChannelFirst, importer.StatusText);
        Equal("nothing stored with no channel named", 0, await world.ReadAsync(db => db.ChatMessages.CountAsync()));

        // The channels in the folder, from the file names alone.
        var found = await importer.DiscoverChannelsAsync();
        Check("the channels in the folder, sorted", found.SequenceEqual(["Local", "Private Chat (2)", "Test Intel"]), string.Join(", ", found));
        Check("kept for Settings", settings.ChatDiscoveredChannels.SequenceEqual(found));
        Equal("what discovery says", string.Format(SettingsText.ChatLogChannelsFound, 3), importer.ProgressText);

        // The intel channel named: Kilo's log read, then Lima's, with the same lines in it, each kept once.
        settings.ChatChannels = ["test intel"];
        Check("the named channel's log read",
              await UntilAsync(async () => await world.ReadAsync(db => db.ChatMessages.CountAsync(m => m.SourceFile == kilo)) == 2, 15));
        await WriteAsync(lima, Header("player_0001", "Test Intel", "Pilot Lima"),
            "[ 2026.11.30 20:15:42 ] Pilot Mike > Sys-Bravo Hostile One",
            "[ 2026.11.30 20:15:50 ] Pilot November > Sys-Bravo clr",
            "[ 2026.11.30 20:16:10 ] Pilot Mike > Sys-Alpha Hostile Two",
            "[ 2026.11.30 20:16:10 ] Pilot Mike > Sys-Alpha Hostile Two");
        Check("the named channel stored, every line once",
              await UntilAsync(async () => await world.ReadAsync(db => db.ChatMessages.CountAsync()) == 3, 15),
              $"{await world.ReadAsync(db => db.ChatMessages.CountAsync())} messages");
        var messages = await world.ReadAsync(db => db.ChatMessages.AsNoTracking().OrderBy(m => m.OccurredAt).ThenBy(m => m.Id).ToListAsync());
        Check("only the named channel", messages.All(m => m.ChannelName == "Test Intel"), string.Join(", ", messages.Select(m => m.ChannelName).Distinct()));
        Check("the first line, with its header's facts", messages.FirstOrDefault() is { SenderName: "Pilot Mike", Message: "Sys-Bravo Hostile One", ChannelId: "player_0001",
                                                                                         OccurredAt: "2026-11-30T20:15:42Z", IsSystemMessage: false,
                                                                                         ListenerCharacterId: GameLogChecks.Kilo, ListenerName: "Pilot Kilo", LineNumber: 10 });
        Check("Lima's copy kept only its own line", messages.Where(m => m.SourceFile == lima).Select(m => m.Message).SequenceEqual(["Sys-Alpha Hostile Two"]));
        Check("a line repeated within one file kept once", messages.Count(m => m.Message == "Sys-Alpha Hostile Two") == 1);
        Check("never a file of a channel not named", await world.ReadAsync(db => db.ChatLogFiles.CountAsync()) == 2);
        Check("the hook told what came in", await Until(() => { lock (tails) return tails.Sum() == 3; }, 8), string.Join(",", tails));
        Check("watching one channel", await Until(() => Said(string.Format(SettingsText.ChatLogStatusWatching, 1)), 8), AllSaid());

        // Intel read from Kilo's file, then the file cut short: the intel goes with the messages.
        var firstId = await world.ReadAsync(db => db.ChatMessages.Where(m => m.SourceFile == kilo).Select(m => m.Id).FirstAsync());
        await world.WithAsync(db =>
        {
            var report = new IntelReport { ReportedAt = "2026-11-30T20:15:42Z", ChannelName = "Test Intel", ReporterName = "Pilot Mike",
                                           SystemName = "Sys-Bravo", Message = "Sys-Bravo Hostile One", ChatMessageId = firstId };
            db.IntelReports.Add(report);
            db.SaveChanges();
            db.IntelReportCharacters.Add(new IntelReportCharacter { IntelReportId = report.Id, CharacterName = "Hostile One" });
        });
        await WriteAsync(kilo, Header("player_0001", "Test Intel", "Pilot Kilo"), "[ 2026.11.30 20:17:00 ] Pilot Mike > Sys-Bravo clr");
        Check("a file cut short is read again",
              await UntilAsync(async () => await world.ReadAsync(db => db.ChatMessages.AnyAsync(m => m.SourceFile == kilo && m.OccurredAt == "2026-11-30T20:17:00Z")), 15));
        Check("its old messages gone", !await world.ReadAsync(db => db.ChatMessages.AnyAsync(m => m.Id == firstId)));
        Check("the intel read from them gone", await world.ReadAsync(db => db.IntelReports.CountAsync()) == 0
                                               && await world.ReadAsync(db => db.IntelReportCharacters.CountAsync()) == 0);
        await importer.StopAsync();
        Equal("stopped", SettingsText.ChatLogStatusStopped, importer.StatusText);

        // A history import over an older session of the channel.
        var oldDay = now.AddDays(-12);
        var old = Path.Combine(logs, $"Test Intel_{oldDay:yyyyMMdd}_{oldDay:HHmmss}_{Lima}.txt");
        await WriteAsync(old, Header("player_0001", "Test Intel", "Pilot Lima"), "[ 2026.11.18 10:00:00 ] Pilot Mike > Sys-Alpha quiet");
        File.SetLastWriteTimeUtc(old, oldDay);
        Equal("the estimate counts only the named channel", 3, importer.EstimateHistoryFiles(30));
        Equal("a narrower window", 2, importer.EstimateHistoryFiles(7));
        await importer.ImportHistoryAsync(30);
        Equal("the history import's verdict", string.Format(SettingsText.ChatLogImportDone, 1, 3), importer.StatusText);
        Check("the old session stored", await world.ReadAsync(db => db.ChatMessages.AnyAsync(m => m.Message == "Sys-Alpha quiet" && m.ListenerName == "Pilot Lima")));
        Check("the intel side told once the import was done", histories.SequenceEqual([1]), string.Join(",", histories));
        Check("not busy once done", !importer.IsBusy);
        await importer.ImportHistoryAsync(30);
        Check("nothing new: nobody told", histories.Count == 1);

        settings.ChatEnabled = false;
        settings.ChatChannels = [];
        importer.AfterTail = null;
        importer.AfterHistoryImport = null;
        await world.ClearAsync("ChatMessages", "ChatLogFiles");
    }

    private static string[] Header(string id, string name, string listener) =>
    [
        "",
        "        ---------------------------------------------------------------",
        "",
        $"          Channel ID:      {id}",
        $"          Channel Name:    {name}",
        $"          Listener:        {listener}",
        "          Session started: 2026.11.30 20:15:00",
        "        ---------------------------------------------------------------",
        "",
    ];

    /// <summary>A chat log as the client writes one: UTF-16 with a byte-order mark, and another
    /// U+FEFF at the start of every message line.</summary>
    private static Task WriteAsync(string path, string[] header, params string[] lines) =>
        File.WriteAllTextAsync(path, string.Concat(header.Select(h => h + "\r\n")) + string.Concat(lines.Select(l => "﻿" + l + "\r\n")),
                               new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
}
