extern alias phone;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Companion;
using EveConsole.Services;
using EveConsole.Services.Online;
using Microsoft.Extensions.DependencyInjection;
using static EveConsole.Tools.CompanionCheck.Checks;
using static EveConsole.Tools.CompanionCheck.PhoneChecks;
using phone::EveConsole.Localization;
using phone::EveConsole.Mobile;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>A phone that is not at home: through a server, and nobody there the wiser.</summary>
internal static class AwayChecks
{
    public static async Task RunAsync(World w)
    {
        await StreamAsync();

        var errors   = w.Get<AppErrorLogger>();
        var identity = w.Get<CompanionIdentity>();
        var devices  = w.Get<CompanionDevices>();
        var away     = w.Get<CompanionAway>();
        var prefs    = w.Get<AppPreferencesService>();
        var settings = new CompanionSettings(errors);
        await using var fake = await FakeRelay.StartAsync();
        // Another in its place: the real one, on this PC, as "address key".
        var real    = Environment.GetEnvironmentVariable("EVECONSOLE_RELAY")?.Split(' ');
        var address = real?[0] ?? fake.Address;

        using var server = new CompanionServer(settings, identity, devices, w.Get<CompanionFeed>(), w.Get<CompanionNews>(), w.Get<CompanionCompare>(), away, w.Services.GetServices<ICompanionScreen>().Append(new HeavyScreen()), errors)
        {
            Look = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(300), RefusalsAMinute = 1000, QuestionsAMinute = 1000, OnlyThisPc = true, NewsWait = TimeSpan.FromSeconds(20),
        };
        settings.SetPort(FreePort());
        settings.SetEnabled(true);
        server.Start();
        await UntilAsync(() => server.State == LocalServerState.Running);

        // ── Before it is turned on ──
        var key = CompanionClient.KeyOf(await identity.PublicKeyAsync());
        using var phoneKey = new PhoneKey();
        using var otherKey = new PhoneKey();
        var paired = await CompanionClient.PairAsync(new(key, await devices.OfferAsync(), [$"127.0.0.1:{settings.Port}"]), phoneKey, "Example phone", "Android 16");
        var other  = await CompanionClient.PairAsync(new(key, await devices.OfferAsync(), [$"127.0.0.1:{settings.Port}"]), otherKey, "Another phone", "Android 16");
        using var phone = new CompanionClient(paired, phoneKey) { HeadStart = TimeSpan.FromMilliseconds(200), StayFor = TimeSpan.FromMilliseconds(300) };
        var relay = new CompanionRelay(server, away, identity, devices, w.Get<OnlineServers>(), errors) { Look = TimeSpan.FromMilliseconds(200), FirstWait = TimeSpan.FromMilliseconds(200) };
        relay.Start();
        Check("away: off until it is turned on, and the phone is told of no other way", paired.Info.Away is null && await away.StateAsync() is { State: AwayState.Off } && (await phone.OverviewAsync(24)).HasCharacters);
        Check("and nobody was asked anything", fake.Hosts + fake.Refused == 0);

        // ── Turned on ──
        await prefs.SetAsync("online.servers", JsonSerializer.Serialize(new[] { new OnlineServer(address, "Example server", "example-client", true) }));
        await away.SetServerAsync(address);
        await UntilAsync(async () => (await away.StateAsync()).State == AwayState.NotSignedIn);
        Check("away: needs somebody signed in to that server", await away.StateAsync() is { State: AwayState.NotSignedIn } said && said.Pc == Environment.MachineName, (await away.StateAsync()).ToString());
        await prefs.SetAsync("online.key@" + address, real?[1] ?? FakeRelay.Key);
        await away.SetServerAsync(address);
        await UntilAsync(async () => (await away.StateAsync()).State == AwayState.Connected);
        Check("away: connected, once somebody is", await away.StateAsync() is { State: AwayState.Connected }, (await away.StateAsync()).ToString());

        var learned = 0;
        phone.ServerChanged += _ => learned++;
        await phone.OverviewAsync(24);
        Check("a phone in the middle of its session at home learns of the other way", learned == 1 && phone.Server.Info.Away is { } way && way.Address == address && way.Word.Length == 43, phone.Server.Info.ToString());
        Check("and goes on at home", !phone.IsAway && fake.Open == 0);
        using var second = new CompanionClient(other, otherKey) { HeadStart = TimeSpan.FromMilliseconds(200), StayFor = TimeSpan.FromMilliseconds(300) };
        await second.OverviewAsync(24);
        Check("each phone has a word of its own", second.Server.Info.Away is { } hers && hers.Word != phone.Server.Info.Away!.Word);
        var schema = w.Get<AgentSchema>();
        Check("the agent is not told of any of it", schema.IsHidden("AppPreferences"));

        // ── Away from home ──
        var changes = 0;
        phone.WayChanged += () => changes++;
        settings.SetEnabled(false);
        await UntilAsync(() => server.State == LocalServerState.Off);
        await Task.Delay(400);
        var overview = await phone.OverviewAsync(24);
        Check("the same questions are answered from elsewhere", overview.HasCharacters && overview.Alerts.Any(a => a is { CharacterName: "Example Pilot" }) && phone.IsAway && changes == 1, $"{phone.IsAway} {changes}");
        var six = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => phone.OverviewAsync(24)));
        Check("several at once", six.All(o => o.HasCharacters));
        await Task.WhenAll(phone.OverviewAsync(24), second.OverviewAsync(24));
        Check("and of two phones", phone.IsAway && second.IsAway);
        var heavy = await phone.ImageAsync(HeavyScreen.Name_, "big", whole: true);
        Check("something heavy arrives as it was sent", SHA256.HashData(heavy).SequenceEqual(SHA256.HashData(HeavyScreen.Picture)), $"{heavy.Length}");
        var waiting = phone.NewsAsync(null, new NotifyWishes(AllAlarms: true));
        var first = await waiting.WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(false);
        waiting = phone.NewsAsync(first.Next, new NotifyWishes(Alarms: true, AllAlarms: true));
        await Task.Delay(500);
        await NewsChecks.FireAsync(w, "Example away alarm", null);
        var news = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Check("an alarm is told at once", news.Items.Any(i => i.Text.Contains("Example away alarm", StringComparison.Ordinal) || i.Title.Contains("Example away alarm", StringComparison.Ordinal)), string.Join(" | ", news.Items));
        await RefusedAsync("nobody is let in from elsewhere", CompanionProblem.Failed, () => PairAwayAsync(phone.Server, phoneKey));

        // ── Out of the house, with a home that says nothing any more rather than no ──
        settings.SetEnabled(true);
        await UntilAsync(() => server.State == LocalServerState.Running);
        if (real is null) await WalkOutAsync(fake, settings.Port, phone.Server, phoneKey);
        settings.SetEnabled(false);
        await UntilAsync(() => server.State == LocalServerState.Off);

        // ── Whoever runs the server ──
        if (real is null)
        {
            string text;
            lock (fake.Overheard) text = Encoding.Latin1.GetString(fake.Overheard.ToArray());
            Check("whoever runs the server hears none of it", fake.Overheard.Length > HeavyScreen.Picture.Length
                && !new[] { "Example", "Pilot", "HTTP/1.1", "/v1/overview", "Bearer", "hasCharacters" }.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)));
            fake.Meddles = true;
            await RefusedAsync("what they changed is not taken for an answer", CompanionProblem.Unreachable, async () => { using var c = Again(phone.Server, phoneKey); await c.OverviewAsync(24); });
            fake.Meddles = false;
            fake.Pretends = PretendAsync;
            await RefusedAsync("nor are they, for the PC", CompanionProblem.NotTheSame, async () => { using var c = Again(phone.Server, phoneKey); await c.OverviewAsync(24); });
            fake.Pretends = null;
            var refused = fake.Refused;
            var stranger = phone.Server with { Info = phone.Server.Info with { Away = phone.Server.Info.Away! with { Word = new string('A', 43) } } };
            await RefusedAsync("a stranger does not get as far as the PC", CompanionProblem.Unreachable, async () => { using var c = Again(stranger, otherKey); await c.OverviewAsync(24); });
            Check("being turned away at the server", fake.Refused > refused);
        }
        await RefusedAsync("a phone's word with another's key", CompanionProblem.Removed, async () => { using var c = Again(phone.Server, otherKey); await c.OverviewAsync(24); });

        // ── The server goes, and comes back ──
        if (real is null)
        {
            var hosts = fake.Hosts;
            fake.HangUp(1001);
            await UntilAsync(() => fake.Hosts > hosts && fake.IsHosted);
            await Task.Delay(400);
            Check("cut off, it connects again", (await phone.OverviewAsync(24)).HasCharacters && phone.IsAway);
            fake.HangUp(4005);
            await UntilAsync(async () => (await away.StateAsync()).State == AwayState.UsedUp);
            Check("used up for the day, it says so and leaves it alone", await away.StateAsync() is { State: AwayState.UsedUp } && !fake.IsHosted);
            foreach (var (status, state) in new[] { (404, AwayState.NotOffered), (403, AwayState.NotAllowed), (400, AwayState.WrongClock), (429, AwayState.UsedUp) })
            {
                fake.Refuses = status;
                await away.SetServerAsync(address);
                await UntilAsync(async () => (await away.StateAsync()).State == state);
                Check($"a server that says {status}: {state}", (await away.StateAsync()).State == state, (await away.StateAsync()).ToString());
            }
            fake.Refuses = null;
            await away.SetServerAsync(address);
            await UntilAsync(() => fake.IsHosted);
        }

        // ── Off the list ──
        await devices.RemoveAsync(other.DeviceId);
        await UntilAsync(() => real is not null || fake.Known.Count == 1);
        await Task.Delay(400);
        await RefusedAsync("a phone taken off the list is not let through either", CompanionProblem.Unreachable, () => second.OverviewAsync(24), orElse: CompanionProblem.Removed);
        Check("while the other goes on", (await phone.OverviewAsync(24)).HasCharacters);

        // ── Home again ──
        settings.SetEnabled(true);
        await UntilAsync(() => server.State == LocalServerState.Running);
        await Task.Delay(400);
        Check("home again, it goes the short way", (await phone.OverviewAsync(24)).HasCharacters && !phone.IsAway);
        await away.SetServerAsync(null);
        // ⚠️ The other parts share this database, and would find a second server they know nothing of.
        await prefs.SetAsync("online.servers", "[]");
        await UntilAsync(() => real is not null || !fake.IsHosted);
        await phone.OverviewAsync(24);
        Check("turned off, it hangs up, and the phone forgets the way", phone.Server.Info.Away is null && (real is not null || !fake.IsHosted) && await away.StateAsync() is { State: AwayState.Off });

        await relay.StopAsync();
        settings.SetEnabled(false);
        await UntilAsync(() => server.State == LocalServerState.Off);
        await RefusedAsync("and has none", CompanionProblem.Unreachable, () => phone.OverviewAsync(24));
        await server.StopAsync();
        await devices.RemoveAllAsync();
    }

    /// <summary>The phone's page about its PC, while the way there changes.</summary>
    public static async Task PageAsync(World w, CompanionServer server, CompanionSettings settings, PhoneViewModel app, OverviewViewModel overview, Action<string> shot)
    {
        var page = (ConnectionViewModel)app.Screen!;
        Check("how it is connected, and that home is the only place", page.Way == MobileText.WayDirect && page.Away == MobileText.AwayOff, $"{page.Way} | {page.Away}");
        await using var fake = await FakeRelay.StartAsync();
        var (away, prefs) = (w.Get<CompanionAway>(), w.Get<AppPreferencesService>());
        await prefs.SetAsync("online.servers", JsonSerializer.Serialize(new[] { new OnlineServer(fake.Address, "Example server", "example-client", true) }));
        await prefs.SetAsync("online.key@" + fake.Address, FakeRelay.Key);
        await away.SetServerAsync(fake.Address);
        var relay = new CompanionRelay(server, away, w.Get<CompanionIdentity>(), w.Get<CompanionDevices>(), w.Get<OnlineServers>(), w.Get<AppErrorLogger>()) { Look = TimeSpan.FromMilliseconds(200), FirstWait = TimeSpan.FromMilliseconds(200) };
        relay.Start();
        await ScreenChecks.UntilAsync(() => fake.IsHosted);
        await overview.RefreshAsync();
        var through = string.Format(MobileText.WayThrough, $"127.0.0.1:{fake.Port}");
        await ScreenChecks.UntilAsync(() => page.Away == through);
        Check("told of a way from elsewhere, it says so at once", page.Away == through && page.Way == MobileText.WayDirect, $"{page.Way} | {page.Away}");
        settings.SetEnabled(false);
        await ScreenChecks.UntilAsync(() => server.State == LocalServerState.Off);
        // With nothing asked: it looks by itself while it is in front.
        await ScreenChecks.UntilAsync(() => page.Way == through);
        await overview.RefreshAsync();
        Check("away from home nothing is missing but the short way", page.Way == through && !overview.IsRemoved && overview.Warning.Length == 0, $"{page.Way} | {overview.Warning}");
        shot("7-connection-away");
        await relay.StopAsync();
        var lost = string.Format(MobileText.CannotReach, page.Name);
        await ScreenChecks.UntilAsync(() => page.Way == lost);
        Check("and with neither it says so", page.Way == lost, page.Way);
        settings.SetEnabled(true);
        await ScreenChecks.UntilAsync(() => server.State == LocalServerState.Running);
        await ScreenChecks.UntilAsync(() => page.Way == MobileText.WayDirect);
        await away.SetServerAsync(null);
        // ⚠️ The other parts share this database, and would find a second server they know nothing of.
        await prefs.SetAsync("online.servers", "[]");
        await overview.RefreshAsync();
        await ScreenChecks.UntilAsync(() => page.Away == MobileText.AwayOff);
        Check("turned off on the PC, home is the only place again", page.Way == MobileText.WayDirect && page.Away == MobileText.AwayOff, $"{page.Way} | {page.Away} | {overview.Warning}");
    }

    /// <summary>
    /// A phone that leaves the Wi-Fi: its connections are not ended, they fall silent, and for a moment it reaches nothing. ⚠️ On a real phone
    /// it once took a minute to go on, waiting for an answer on one of those.
    /// </summary>
    private static async Task WalkOutAsync(FakeRelay fake, int port, PairedServer server, IDeviceKey key)
    {
        async Task<TimeSpan> LeaveAsync(string what, Func<CompanionClient, Task> go, Action<CompanionClient>? tell = null)
        {
            await using var wifi = new Wifi(port);
            using var phone = new CompanionClient(server with { Info = server.Info with { Addresses = [$"127.0.0.1:{wifi.Port}"] } }, key);
            await phone.OverviewAsync(24);
            // What it learned at home it would find the PC by without the Wi-Fi.
            using var there = new CompanionClient(phone.Server with { Info = phone.Server.Info with { Addresses = [$"127.0.0.1:{wifi.Port}"] } }, key) { Learns = false, DoubtOpenAfter = TimeSpan.FromSeconds(3) };
            await there.OverviewAsync(24);
            var wasHome = !there.IsAway;
            (wifi.IsSilent, fake.IsOutOfReach) = (true, true);
            _ = Task.Run(async () => { await Task.Delay(2000); fake.IsOutOfReach = false; });
            var began = System.Diagnostics.Stopwatch.StartNew();
            tell?.Invoke(there);
            try { await go(there); } catch (CompanionException ex) { Check($"{what}: answered", false, ex.Message); }
            fake.IsOutOfReach = false;
            Check($"{what}: soon goes on through the server", wasHome && there.IsAway && began.Elapsed < TimeSpan.FromSeconds(12), $"{wasHome} {there.IsAway} {began.Elapsed.TotalSeconds:0.0} s");
            return began.Elapsed;
        }
        await LeaveAsync("a question right after the Wi-Fi went", p => p.OverviewAsync(24));
        await LeaveAsync("told by the phone that it moved", p => p.OverviewAsync(24), p => p.Moved());
        // The question that is left open for news has all the time in the world, and finds out by itself nevertheless.
        await LeaveAsync("news, with no word of a move", p => p.NewsAsync(null, new(true, true)));
        await LeaveAsync("its settings page", async p => { while (!await p.LookAsync()) await Task.Delay(1000); });
    }

    /// <summary>The way to the PC at home, which can fall silent.</summary>
    internal sealed class Wifi : IAsyncDisposable
    {
        private readonly System.Net.Sockets.TcpListener _door;
        private readonly CancellationTokenSource _stop = new();
        public int Port { get; }
        public volatile bool IsSilent;

        public Wifi(int to, int at = 0)
        {
            _door = new(System.Net.IPAddress.Loopback, at);
            _door.Start();
            Port = ((System.Net.IPEndPoint)_door.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var here = await _door.AcceptTcpClientAsync(_stop.Token);
                        var there = new System.Net.Sockets.TcpClient();
                        await there.ConnectAsync(System.Net.IPAddress.Loopback, to, _stop.Token);
                        _ = PassAsync(here.GetStream(), there.GetStream());
                        _ = PassAsync(there.GetStream(), here.GetStream());
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or System.Net.Sockets.SocketException) { /* the check is over */ }
            });
        }

        private async Task PassAsync(Stream from, Stream to)
        {
            var buffer = new byte[16_384];
            try
            {
                while (await from.ReadAsync(buffer, _stop.Token) is > 0 and var n)
                    if (!IsSilent) await to.WriteAsync(buffer.AsMemory(0, n), _stop.Token);
                if (!IsSilent) await to.DisposeAsync();
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { /* the other end went */ }
        }

        public async ValueTask DisposeAsync() { await _stop.CancelAsync(); _door.Stop(); }
    }

    private static CompanionClient Again(PairedServer server, IDeviceKey key) => new(server, key) { HeadStart = TimeSpan.FromMilliseconds(100) };

    private static async Task PairAwayAsync(PairedServer server, PhoneKey key)
    {
        using var tls = new SslStream(await RelayPhone.ConnectAsync(server.Info.Away!, server.Key, CancellationToken.None), false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync("eveconsole");
        var body = JsonSerializer.Serialize(new { secret = new string('A', 22), deviceName = "Stranger", platform = "Test", publicKey = Convert.ToBase64String(key.PublicKey) });
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"POST {CompanionApi.Pair} HTTP/1.1\r\nHost: eveconsole\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
        var answer = await new StreamReader(tls).ReadToEndAsync();
        if (answer.StartsWith("HTTP/1.1 404", StringComparison.Ordinal)) throw new CompanionException(CompanionProblem.Failed);
        throw new CompanionException(CompanionProblem.Gone, answer);
    }

    /// <summary>Somebody at the server who answers in the PC's place, with a certificate that says all the right things.</summary>
    private static async Task PretendAsync(Stream stream)
    {
        using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var bare = new CertificateRequest("CN=EVE Console", made, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(9));
        using var certificate = X509CertificateLoader.LoadPkcs12(bare.Export(X509ContentType.Pkcs12), null);
        using var tls = new SslStream(stream);
        try { await tls.AuthenticateAsServerAsync(certificate); }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { /* which is as it should be */ }
    }

    /// <summary>The two ends of one connection, straight to each other.</summary>
    private static async Task StreamAsync()
    {
        RelayStream a = null!, b = null!;
        int onItsWay = 0, most = 0, left = 0;
        a = new((piece, _) => { if (piece.Span[0] == 0) most = Math.Max(most, Interlocked.Add(ref onItsWay, piece.Length - 1)); Check1(b.Hear(piece.Span)); return Task.CompletedTask; }, () => { left++; b.End(); });
        // ⚠️ Taken off when it is said, not when the read below returns: by then the next piece may have been sent.
        b = new((piece, _) => { if (piece.Span[0] == 1) Interlocked.Add(ref onItsWay, -System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(piece.Span[1..])); Check1(a.Hear(piece.Span)); return Task.CompletedTask; }, () => a.End());
        var sent = RandomNumberGenerator.GetBytes(3_000_000);
        var writing = Task.Run(async () => { await a.WriteAsync(sent); await a.DisposeAsync(); });
        await Task.Delay(100);
        Check("one who does not read is not sent without end", !writing.IsCompleted && most == RelayStream.Window, $"{most}");
        using var got = new MemoryStream();
        var buffer = new byte[7001];
        while (await b.ReadAsync(buffer) is > 0 and var n) got.Write(buffer, 0, n);
        await writing;
        Check("all of it arrives, in order, and then the end", got.ToArray().AsSpan().SequenceEqual(sent) && left == 1 && most <= RelayStream.Window, $"{got.Length} {most}");
        var threw = false;
        try { await b.WriteAsync(new byte[10]); } catch (IOException) { threw = true; }
        Check("nothing can be said to one who left", threw);

        var c = new RelayStream((_, _) => Task.CompletedTask, () => { });
        var piece = new byte[60_001];
        var taken = 0;
        while (taken < 10 && c.Hear(piece)) taken++;
        Check("one who sends more than was agreed is hung up on", taken == RelayStream.Window / 60_000, $"{taken}");
        Check("and one who says more was taken than was sent", !c.Hear([1, 0, 0, 1, 0]));

        static void Check1(bool ok) { if (!ok) throw new InvalidOperationException("A piece was not taken."); }
    }
}

/// <summary>A screen of these checks' own with a picture far larger than what may be on its way at once.</summary>
internal sealed class HeavyScreen : ICompanionScreen
{
    public const string Name_ = "heavy";
    public static readonly byte[] Picture = RandomNumberGenerator.GetBytes(2_500_000);

    public string Id      => Name_;
    public string Name    => "Heavy";
    public string Icon    => "item";
    public string Heading => "Checks";

    public Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct) => Task.FromResult(new ScreenReply(AppClock.UtcNow, []));
    public Task<ActReply> ActAsync(ActRequest act, CancellationToken ct) => throw new GoneException();
    public Task<byte[]?> ImageAsync(string of, CancellationToken ct) => Task.FromResult<byte[]?>(Picture);
}
