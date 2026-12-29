using System.Globalization;
using EveConsole.Companion;
using EveConsole.Data;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;
using EveConsole.Tools.CompanionCheck;
using Microsoft.Data.Sqlite;
using Npgsql;

// ─────────────────────────────────────────────────────────────────────────────
//  Companion check
//
//  Can a phone let in by the code on this PC's screen ask what the phone app shows; and can anything else? The real
//  server on a real port, the phone's own end of it, and a made-up database.
//
//    · the code: read back as written, short enough to show, good for one phone and not for ever
//    · the key: the same for every process on the database, never in a table the agent may read
//    · who is answered: a phone on the list, and not one that was taken off, signs with another key, or guesses
//    · who the phone talks to: nobody without the key from the code, and the right one among several
//    · from elsewhere, through a server: the same answers, and whoever runs that server can neither read nor change them,
//      nor pass for the PC
//    · the Overview: the alerts and figures the PC shows, and an alert dismissed there gone here
//    · the phone app's own screens, drawn at a phone's size and tapped, against that same server
//
//  WHY. This is the one part of EVE Console that listens to the whole network. A phone let in that should not have been
//  would look exactly like one that should.
//
//  --serve [address:port ...] checks nothing: it is that server, on this PC only, with a new code printed every few
//  minutes, and drawn in code.png beside its other files, for a phone app being worked on. An emulated Android phone reaches it at 10.0.2.2:21599.
//
//  --part phone|away|screens|talk runs only that much of it, for running them side by side: the server, reaching it from
//  elsewhere, the phone app's screens, or what is said and asked on them. --loud says each check as it is made.
//  EVECONSOLE_RELAY="http://127.0.0.1:8080/ key" has "away" go through a real server of the online services instead of its own.
//
//  SQLite always. PostgreSQL when EVECONSOLE_PG names a server, in a database of its own that is dropped after;
//  --require-pg makes its absence a failure, and --only-pg leaves SQLite out.
// ─────────────────────────────────────────────────────────────────────────────

// ⚠️ For every thread: the server answers on its own, and those have the machine's culture, which on a build machine is none.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
SQLitePCL.Batteries_V2.Init();

var server = Environment.GetEnvironmentVariable("EVECONSOLE_PG");
if (string.IsNullOrEmpty(server) && args.Contains("--require-pg"))
{
    Console.Error.WriteLine("EVECONSOLE_PG names no server, and --require-pg asked for one.");
    return 2;
}

var scratch = Path.Combine(Path.GetTempPath(), $"companioncheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
AppConfig.UseProfile(scratch);
// Never the database a developer's environment points the app at.
// ⚠️ Nothing leaves this PC: whatever the made-up web has no answer for ends at a closed port. A phone reaches the PC by its number, past it.
System.Net.Http.HttpClient.DefaultProxy = new System.Net.WebProxy("http://127.0.0.1:9") { BypassList = [@"^https?://\d+\.\d+\.\d+\.\d+[:/]", @"^https?://localhost[:/]", @"^ws://127\.0\.0\.1[:/]"] };
Environment.SetEnvironmentVariable("EVECONSOLE_DB_CONNECTION", null);

try
{
    if (args.FirstOrDefault() == "--serve") { await ServeAsync(args[1..]); return 0; }
    if (Array.IndexOf(args, "--part") is >= 0 and var at && at + 1 < args.Length) Checks.Part = args[at + 1];
    Checks.Loud = args.Contains("--loud");
    if (!args.Contains("--only-pg")) await RunAsync(DbBackend.Sqlite);
    if (!string.IsNullOrEmpty(server)) await PostgresAsync(server);
    else Console.WriteLine("No EVECONSOLE_PG, so nothing was tried on PostgreSQL.");
}
finally
{
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
    catch (UnauthorizedAccessException) { /* the same */ }
}

Console.WriteLine($"Companion check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

static async Task RunAsync(DbBackend engine)
{
    foreach (var file in Directory.GetFiles(AppConfig.AppDataDir, "*.json")) File.Delete(file);
    DbEngine.Pin(engine);
    Checks.Engine = DbEngine.DisplayName;
    try
    {
        await using var world = await World.StartAsync();
        if (Checks.Runs("phone")) await PhoneChecks.RunAsync(world);
        if (Checks.Runs("away"))  await AwayChecks.RunAsync(world);
        if (Checks.Runs("screens") || Checks.Runs("talk")) await ScreenChecks.RunAsync(world);
    }
    catch (Exception ex) { Checks.Check("the check itself", false, ex.ToString()); }
}

static async Task ServeAsync(string[] addresses)
{
    const int port = 21599;
    DbEngine.Pin(DbBackend.Sqlite);
    await using var world = await World.StartAsync();
    var devices  = world.Get<CompanionDevices>();
    var settings = world.Get<CompanionSettings>();
    settings.SetPort(port);
    settings.SetEnabled(true);
    using var server = new CompanionServer(settings, world.Get<CompanionIdentity>(), devices, world.Get<CompanionFeed>(), world.Get<CompanionNews>(), world.Get<CompanionCompare>(), world.Get<CompanionAway>(), world.Services.GetServices<ICompanionScreen>(), world.Get<AppErrorLogger>()) { OnlyThisPc = true };
    server.Start();
    await ScreenChecks.TalkForAPhoneAsync(world);
    var key = CompanionClient.KeyOf(await world.Get<CompanionIdentity>().PublicKeyAsync());

    // Behind a door that can fall silent, as a network that is gone does: "silent" and "speaks", typed here.
    var door = Environment.GetEnvironmentVariable("EVECONSOLE_DOOR") is { } at ? new AwayChecks.Wifi(port, int.Parse(at)) : null;

    // With EVECONSOLE_RELAY it is reached from elsewhere as well; "away" and "home" typed here take the short way from the phone and give it back.
    if (Environment.GetEnvironmentVariable("EVECONSOLE_RELAY")?.Split(' ') is [var relayAt, var relayKey])
    {
        var prefs = world.Get<AppPreferencesService>();
        await prefs.SetAsync("online.servers", System.Text.Json.JsonSerializer.Serialize(new[] { new EveConsole.Services.Online.OnlineServer(relayAt, "Example server", "example-client", true) }));
        await prefs.SetAsync("online.key@" + relayAt, relayKey);
        await world.Get<CompanionAway>().SetServerAsync(relayAt);
        new CompanionRelay(server, world.Get<CompanionAway>(), world.Get<CompanionIdentity>(), devices, world.Get<EveConsole.Services.Online.OnlineServers>(), world.Get<AppErrorLogger>()).Start();
    }

    // Any other line is an alarm that goes off, one with a "?" at its end one that can be answered, one with a "!" one that only leaves an alert.
    // "seen": somebody at the PC sees to the last of each. "job": one more is finished, "delivered": all of them are.
    _ = Task.Run(async () =>
    {
        EveConsole.Models.AlarmAck? asked = null;
        while (await Console.In.ReadLineAsync() is { } line)
            if (line is "away" or "home") settings.SetEnabled(line == "home");
            else if (line is "silent" or "speaks") door?.IsSilent = line == "silent";
            else if (line == "seen")
            {
                if (asked is not null) await world.Get<AlarmActionRunner>().AcknowledgeAsync(asked);
                if (await world.Get<OverviewData>().AlarmAlertsAsync() is [var newest, ..]) await world.Get<OverviewData>().DismissAlarmAlertAsync(newest.Id);
            }
            else if (line == "job") await NewsChecks.JobAsync(world, 990_000_000 + Random.Shared.Next(1_000_000));
            else if (line == "delivered") await NewsChecks.DeliverAsync(world);
            else if (line.EndsWith('!')) await NewsChecks.AlertAsync(world, line);
            else if (line.Length > 0) await NewsChecks.FireAsync(world, line, line.EndsWith('?') ? asked = new(7, "example", line, 30) : null);
    });
    // Nobody sits in front of it: whoever compares numbers with it is let in.
    var secret = "";
    var compare = world.Get<CompanionCompare>();
    compare.Asked += phone => Task.Run(async () =>
    {
        Console.WriteLine($"{phone.Name} should show {phone.Number}");
        await Task.Delay(TimeSpan.FromSeconds(8));
        await compare.AnswerAsync(phone, secret);
    });
    while (true)
    {
        var link = new PairingLink(key, secret = await devices.OfferAsync(), addresses.Length > 0 ? addresses : [$"10.0.2.2:{port}"]).ToText();
        var picture = Path.Combine(AppConfig.AppDataDir, "code.png");
        Draw(QrCode.Encode(link)!, picture);
        Console.WriteLine($"{link}\n{picture}");
        await Task.Delay(CompanionDevices.OfferLife - TimeSpan.FromMinutes(1));
    }
}

/// <summary>As a camera held in front of the PC would see it: the code with room around it.</summary>
static void Draw(bool[,] code, string file)
{
    const int dot = 10, around = 20;
    var size = (code.GetLength(0) + 2 * around) * dot;
    using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(size, size));
    surface.Canvas.Clear(SkiaSharp.SKColors.White);
    using var ink = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black };
    for (var y = 0; y < code.GetLength(0); y++)
        for (var x = 0; x < code.GetLength(1); x++)
            if (code[y, x]) surface.Canvas.DrawRect((x + around) * dot, (y + around) * dot, dot, dot, ink);
    using var image = surface.Snapshot();
    using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
    using var stream = File.Create(file);
    png.SaveTo(stream);
}

static async Task PostgresAsync(string server)
{
    var name  = $"companioncheck_{Guid.NewGuid():N}";
    var admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
    await ExecAsync(admin, $"CREATE DATABASE \"{name}\"");
    try
    {
        Environment.SetEnvironmentVariable("EVECONSOLE_DB_CONNECTION", new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString);
        await RunAsync(DbBackend.Postgres);
    }
    finally
    {
        Environment.SetEnvironmentVariable("EVECONSOLE_DB_CONNECTION", null);
        NpgsqlConnection.ClearAllPools();
        await ExecAsync(admin, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
    }
}

static async Task ExecAsync(string connection, string sql)
{
    await using var conn = new NpgsqlConnection(connection);
    await conn.OpenAsync();
    await using var cmd = new NpgsqlCommand(sql, conn);
    await cmd.ExecuteNonQueryAsync();
}

namespace EveConsole.Tools.CompanionCheck
{
    /// <summary>The tally every section reports into.</summary>
    internal static class Checks
    {
        public static string Engine = "";
        public static int Count;
        /// <summary>The one part asked for, or null for all of it.</summary>
        public static string? Part;
        public static bool Loud;
        public static bool Runs(string part) => Part is null || Part == part;
        public static readonly List<string> Failures = [];

        public static void Check(string name, bool ok, string detail = "")
        {
            Count++;
            if (Loud) Console.WriteLine($"{Environment.TickCount64 / 1000 % 1000,4}s {(ok ? "ok  " : "FAIL")} {name}");
            if (!ok) Failures.Add($"  FAIL  [{Engine}] {name}{(detail.Length > 0 ? "  — " + detail : "")}");
        }
    }
}
