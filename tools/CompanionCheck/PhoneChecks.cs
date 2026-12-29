using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using EveConsole.Agent;
using EveConsole.Companion;
using EveConsole.Data;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.CompanionCheck.Checks;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>A phone's key, in memory here.</summary>
internal sealed class PhoneKey : IDeviceKey, IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();
    public byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    public void Dispose() => _key.Dispose();
}

internal static class PhoneChecks
{
    public static async Task RunAsync(World w)
    {
        Links();
        var errors   = w.Get<AppErrorLogger>();
        var identity = w.Get<CompanionIdentity>();
        var devices  = w.Get<CompanionDevices>();
        var settings = new CompanionSettings(errors);
        Addresses(settings);

        using var server = new CompanionServer(settings, identity, devices, w.Get<CompanionFeed>(), w.Get<CompanionNews>(), w.Get<CompanionCompare>(), w.Get<CompanionAway>(), w.Services.GetServices<ICompanionScreen>(), errors)
        {
            Look = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(300), RefusalsAMinute = 1000, OnlyThisPc = true,
        };
        settings.SetPort(FreePort());
        server.Start();
        await Task.Delay(300);
        Check("off until it is turned on", !settings.Enabled && server.State == LocalServerState.Off && !await ListensAsync(settings.Port), server.State.ToString());
        settings.SetEnabled(true);
        await UntilAsync(() => server.State == LocalServerState.Running);
        Check("turned on, it runs", server.State == LocalServerState.Running, $"{server.State} {server.Problem}");

        // ── The key ──
        var key = CompanionClient.KeyOf(await identity.PublicKeyAsync());
        using (var other = new CompanionIdentity(w.Get<ClientSignals>()))
            Check("another process on this database is known by the same key", CompanionClient.KeyOf(await other.PublicKeyAsync()) == key);
        var schema = w.Get<AgentSchema>();
        Check("the agent is not told of the phones", schema.IsHidden("CompanionDevices") && schema.IsHidden("CompanionOffers") && !schema.TableNames.Any(t => t.StartsWith("Companion", StringComparison.Ordinal)));

        // ── Letting a phone in ──
        var here = $"127.0.0.1:{settings.Port}";
        using var phoneKey = new PhoneKey();
        using var strangerKey = new PhoneKey();
        var secret = await devices.OfferAsync();
        var link = new PairingLink(key, secret, [here]);
        await RefusedAsync("a code that was never shown", CompanionProblem.BadCode,
            () => CompanionClient.PairAsync(link with { Secret = new string('A', 22) }, strangerKey, "Stranger", "Test"));
        Check("the code has let nobody in yet", await devices.LetInByAsync(secret) is null);
        var paired = await CompanionClient.PairAsync(link, phoneKey, "Example\nphone", "Android 16");
        Check("the code lets a phone in", paired.Key == key && paired.DeviceId.Length == 16 && paired.Info.Name == Environment.MachineName && paired.Info.Addresses.Contains(here), paired.ToString());
        Check("and the PC's screen is told which", await devices.LetInByAsync(secret) is { Name: "Examplephone", Platform: "Android 16" });
        await RefusedAsync("the same code again", CompanionProblem.BadCode, () => CompanionClient.PairAsync(link, strangerKey, "Stranger", "Test"));

        var withdrawn = await devices.OfferAsync();
        await devices.WithdrawAsync(withdrawn);
        await RefusedAsync("a code no longer shown", CompanionProblem.BadCode, () => CompanionClient.PairAsync(link with { Secret = withdrawn }, strangerKey, "Stranger", "Test"));
        var old = await devices.OfferAsync();
        await using (var db = await w.OpenAsync())
            await db.CompanionOffers.Where(o => o.DeviceId == null).ExecuteUpdateAsync(s => s.SetProperty(o => o.ExpiresAt, AppClock.UtcNow.AddSeconds(-1)));
        await RefusedAsync("a code that ran out", CompanionProblem.BadCode, () => CompanionClient.PairAsync(link with { Secret = old }, strangerKey, "Stranger", "Test"));
        var contested = await devices.OfferAsync();
        var both = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => devices.LetInAsync(contested, $"Racer {i}", "Test", strangerKey.PublicKey)));
        Check("one code at one moment lets one phone in", both.Count(d => d is not null) == 1, $"{both.Count(d => d is not null)}");
        await devices.RemoveAsync(both.First(d => d is not null)!.Id);
        await using (var db = await w.OpenAsync())
        {
            var stored = await db.CompanionOffers.AsNoTracking().ToListAsync();
            Check("no code is written down", stored.Count > 0 && stored.All(o => o.Hash != secret && o.Hash.Length == 64));
        }

        // ── What it shows ──
        using var phone = new CompanionClient(paired, phoneKey);
        var overview = await phone.OverviewAsync(24);
        Check("the alarm first among the alerts", overview.HasCharacters && overview.Alerts is [{ Message: "Example alarm — it went off", DismissKey: not null }, ..], string.Join(" | ", overview.Alerts.Select(a => a.Message)));
        Check("a character's empty queue, and whose", overview.Alerts.Any(a => a is { Place: "Skills", CharacterId: World.Pilot, CharacterName: "Example Pilot", DismissKey: null }));
        Check("a day's trade", overview is { Hours: 24, Activity: { Sales: 1, Sold: 10_000, Purchases: 1, Bought: 10_000 } }, overview.Activity.ToString());
        var week = await phone.OverviewAsync(168);
        Check("a week's", week.Activity is { Sales: 2, Sold: 20_000 }, week.Activity.ToString());
        await phone.DismissAlertAsync(overview.Alerts[0].DismissKey!);
        Check("an alert dismissed on the phone is gone", !(await phone.OverviewAsync(24)).Alerts.Any(a => a.Message.StartsWith("Example alarm", StringComparison.Ordinal))
            && (await w.Get<OverviewData>().AlarmAlertsAsync()).Count == 0);
        await RefusedAsync("dismissing what is no alert", CompanionProblem.Failed, () => phone.DismissAlertAsync("alarm:1 OR 1=1"));
        await RefusedAsync("nor one with half a notification", CompanionProblem.Failed, () => phone.DismissAlertAsync("notif:1:2,3"));
        var six = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => phone.OverviewAsync(24)));
        Check("several questions at once", six.All(o => o.HasCharacters));
        Check("it was seen", await devices.FindAsync(paired.DeviceId) is { LastSeenAt: not null });

        await NewsChecks.AskAsync(w, phone);
        await NewsChecks.AlertsAsync(w, phone);

        // ── The server starts again, or another process takes over: the phone's owner notices nothing ──
        await NewsChecks.CutOffAsync(phone, async () =>
        {
            settings.SetEnabled(false);
            await UntilAsync(() => server.State == LocalServerState.Off);
        }, CompanionProblem.Unreachable);
        await RefusedAsync("turned off", CompanionProblem.Unreachable, () => phone.OverviewAsync(24));
        using (var second = new CompanionServer(settings, identity, devices, w.Get<CompanionFeed>(), w.Get<CompanionNews>(), w.Get<CompanionCompare>(), w.Get<CompanionAway>(), w.Services.GetServices<ICompanionScreen>(), errors) { Look = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(300), RefusalsAMinute = 1000, OnlyThisPc = true })
        {
            await server.StopAsync();
            settings.SetEnabled(true);
            second.Start();
            await UntilAsync(() => second.State == LocalServerState.Running);
            Check("another process answers the same phone", (await phone.OverviewAsync(24)).HasCharacters);
            server.Start();
            await UntilAsync(() => server.State == LocalServerState.PortTaken);
            Check("and the first leaves it to it", server.State == LocalServerState.PortTaken, server.State.ToString());
            await second.StopAsync();
        }
        await UntilAsync(() => server.State == LocalServerState.Running);
        Check("until it is needed again", server.State == LocalServerState.Running && (await phone.OverviewAsync(24)).HasCharacters, server.State.ToString());

        // ── Who is not answered ──
        using (var forger = new CompanionClient(paired, strangerKey))
            await RefusedAsync("a phone's name with another's key", CompanionProblem.Removed, () => forger.OverviewAsync(24));
        await RefusedAsync("a phone that was never let in", CompanionProblem.Removed, async () => { using var c = new CompanionClient(paired with { DeviceId = "0123456789abcdef" }, phoneKey); await c.OverviewAsync(24); });
        foreach (var (what, method, path, want) in new[]
        {
            ("the Overview with no session", HttpMethod.Get, CompanionApi.Overview, HttpStatusCode.Unauthorized),
            ("dismissing with no session", HttpMethod.Post, CompanionApi.DismissAlert, HttpStatusCode.Unauthorized),
            ("a page that is not there", HttpMethod.Get, "/v1/characters", HttpStatusCode.NotFound),
            ("pairing with nonsense", HttpMethod.Post, CompanionApi.Pair, HttpStatusCode.BadRequest),
        })
        {
            var got = await RawAsync(settings.Port, method, path);
            Check($"{what}: {(int)want}", got.Status == want, got.ToString());
        }
        var logged = await LoggedAsync(w);
        foreach (var path in new[] { CompanionApi.Pair, CompanionApi.Compare, CompanionApi.CompareNumber, CompanionApi.CompareWait, CompanionApi.Challenge, CompanionApi.Session })
        {
            var got = await RawAsync(settings.Port, HttpMethod.Post, path, "{}");
            Check($"{path} with everything left out: 400", got.Status == HttpStatusCode.BadRequest, got.ToString());
        }
        Check("and none of it fills the log", await LoggedAsync(w) == logged);
        await CrowdAsync(settings.Port);
        Check("while the phone goes on", (await phone.OverviewAsync(24)).HasCharacters);
        var hello = await RawAsync(settings.Port, HttpMethod.Get, CompanionApi.Hello);
        Check("a stranger learns that it is an EVE Console, and no more", hello.Text == """{"app":"eve-console","version":1}""", hello.Text);
        Check("nothing is said unencrypted", !await SpeaksPlainlyAsync(settings.Port));

        // ── Who the phone talks to ──
        using (var fooled = new CompanionClient(paired with { Key = CompanionClient.KeyOf(strangerKey.PublicKey) }, phoneKey))
            await RefusedAsync("a server with another key", CompanionProblem.NotTheSame, () => fooled.OverviewAsync(24));
        await using (var printer = new Impostor())
        {
            using var travelled = new CompanionClient(paired with { Info = paired.Info with { Addresses = [$"127.0.0.1:{printer.Port}", $"127.0.0.1:{FreePort()}", here] } }, phoneKey);
            var moved = 0;
            travelled.ServerChanged += _ => moved++;
            Check("the right one is found among others", (await travelled.OverviewAsync(24)).HasCharacters);
            Check("and its addresses are brought up to date", moved == 1 && travelled.Server.Info.Addresses.Count >= 1, string.Join(", ", travelled.Server.Info.Addresses));
            using var lost = new CompanionClient(paired with { Info = paired.Info with { Addresses = [$"127.0.0.1:{printer.Port}"] } }, phoneKey);
            await RefusedAsync("only somebody else there", CompanionProblem.NotTheSame, () => lost.OverviewAsync(24));
            Check("who is told nothing", printer.Heard == 0, $"{printer.Heard} bytes");
        }

        // ── Off the list ──
        await NewsChecks.CutOffAsync(phone, async () =>
        {
            await devices.RemoveAsync(paired.DeviceId);
            await w.Get<ClientSignals>().PublishAsync(System.Text.Json.JsonSerializer.Serialize(new EveConsole.Models.AlarmSignal { Kind = EveConsole.Models.AlarmSignal.SignalKind, PhoneTitle = "Not for you" }));
        }, CompanionProblem.Removed);
        await RefusedAsync("a phone taken off the list, in the middle of its session", CompanionProblem.Removed, () => phone.OverviewAsync(24));
        var again = await CompanionClient.PairAsync(link with { Secret = await devices.OfferAsync() }, phoneKey, "Example phone", "Android 16");
        again = await CompanionClient.PairAsync(link with { Secret = await devices.OfferAsync() }, phoneKey, "Example phone", "Android 16");
        Check("let in twice, it is on the list once", await devices.ListAsync() is [{ } once] && once.Id == again.DeviceId);
        using (var back = new CompanionClient(again, phoneKey))
        {
            Check("it can be let in again", (await back.OverviewAsync(24)).HasCharacters);
            await back.LeaveAsync();
            Check("and take itself off", (await devices.ListAsync()).Count == 0);
        }

        await CompareChecks.AskAsync(w, here, key);

        // ── Another key, made by any EVE Console on this database ──
        await identity.RenewAsync();
        await devices.RemoveAllAsync();
        var newKey = CompanionClient.KeyOf(await identity.PublicKeyAsync());
        Check("a new key is another", newKey != key);
        link = link with { Key = newKey };
        await Task.Delay(500);
        await UntilAsync(() => server.State == LocalServerState.Running);
        var anew = await CompanionClient.PairAsync(link with { Secret = await devices.OfferAsync() }, phoneKey, "Example phone", "Android 16");
        Check("and the server shows it from then on", anew.Key == newKey);
        await devices.RemoveAllAsync();

        // ── Too many ──
        settings.SetEnabled(false);
        await UntilAsync(() => server.State == LocalServerState.Off);
        await server.StopAsync();
        using var strict = new CompanionServer(settings, identity, devices, w.Get<CompanionFeed>(), w.Get<CompanionNews>(), w.Get<CompanionCompare>(), w.Get<CompanionAway>(), w.Services.GetServices<ICompanionScreen>(), errors) { Look = TimeSpan.FromMilliseconds(100), RefusalsAMinute = 3 };
        settings.SetEnabled(true);
        strict.Start();
        await UntilAsync(() => strict.State == LocalServerState.Running);
        for (var i = 0; i < 3; i++) await RefusedAsync($"guess {i + 1}", CompanionProblem.BadCode, () => CompanionClient.PairAsync(link with { Secret = new string('B', 22) }, strangerKey, "Stranger", "Test"));
        await RefusedAsync("and no more guesses", CompanionProblem.TooMany, () => CompanionClient.PairAsync(link with { Secret = new string('B', 22) }, strangerKey, "Stranger", "Test"));
        await strict.StopAsync();
        settings.SetEnabled(false);
    }

    private static void Links()
    {
        var key = new string('k', 43);
        var secret = new string('s', 21) + "w";   // the last holds two bits of sixteen bytes, and four that must be none
        var link = new PairingLink(key, secret, ["192.168.1.20:21568", "[fd00::1]:21568", "home.example.com:4000"]);
        var read = PairingLink.Read(link.ToText());
        Check("a code reads back as it was written", read is not null && read.Key == key && read.Secret == secret && read.Addresses.SequenceEqual(link.Addresses), link.ToText());
        var full = new PairingLink(key, secret, [.. Enumerable.Range(100, 9).Select(i => $"192.168.100.{i}:21568")]);
        Check("it is short enough to show, and keeps the likeliest addresses", QrCode.Encode(full.ToText(213)) is not null
            && PairingLink.Read(full.ToText(213))!.Addresses is { Count: >= 4 } kept && kept[0] == "192.168.100.100:21568", full.ToText(213));
        foreach (var wrong in new[] { null, "", "https://example.com", "eveconsole://pair?v=1", link.ToText().Replace("v=1", "v=2", StringComparison.Ordinal), link.ToText().Replace("&s=s", "&s=", StringComparison.Ordinal),
            $"eveconsole://pair?v=1&k={key}&s={secret}", $"eveconsole://pair?v=1&k={key}&s={secret}&a=nowhere", $"eveconsole://pair?v=1&k={key}&s={secret}&a=1.2.3.4:99999" })
            Check($"no code: {wrong}", PairingLink.Read(wrong) is null);
        Check("addresses", PairingLink.ReadAddress("10.0.0.2:1") is ("10.0.0.2", 1) && PairingLink.ReadAddress("[::1]:80") is ("::1", 80) && PairingLink.ReadAddress("a b:80") is null && PairingLink.ReadAddress(":80") is null);
    }

    private static void Addresses(CompanionSettings settings)
    {
        Check("an address of one's own, with a port put to it", settings.SetExtraAddress(" pc.example.com ") && settings.Addresses()[0] == $"pc.example.com:{settings.Port}", settings.Addresses()[0]);
        Check("or with its own", settings.SetExtraAddress("pc.example.com:4000") && settings.Addresses()[0] == "pc.example.com:4000", settings.Addresses()[0]);
        Check("or an IPv6 one", settings.SetExtraAddress("fd00::1") && settings.Addresses()[0] == $"[fd00::1]:{settings.Port}", settings.Addresses()[0]);
        Check("and nothing that is not one", !settings.SetExtraAddress("not an address") && settings.ExtraAddress == "fd00::1");
        settings.SetExtraAddress("");
        Check("a home network on a virtual switch is one, and what ends inside the PC is not",
            LocalAddresses.RankOf("vEthernet (Home)", "Hyper-V Virtual Ethernet Adapter", true) == 0 && LocalAddresses.RankOf("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", false) is null
            && LocalAddresses.RankOf("Ethernet", "Example Network Card", true) == 0 && LocalAddresses.RankOf("My VPN", "WireGuard Tunnel", false) == 1);
        Check("this PC's own", settings.Addresses().All(a => PairingLink.ReadAddress(a) is not null && !a.StartsWith("127.", StringComparison.Ordinal) && !a.StartsWith("169.254.", StringComparison.Ordinal)));
    }

    // ── Help ─────────────────────────────────────────────────────────────────

    internal static async Task RefusedAsync(string who, CompanionProblem want, Func<Task> ask, CompanionProblem? orElse = null)
    {
        try { await ask(); Check($"{who}: {want}", false, "it was let through"); }
        catch (CompanionException ex) { Check($"{who}: {want}", ex.Problem == want || ex.Problem == orElse, $"{ex.Problem}: {ex.Message} {ex.InnerException?.Message}"); }
    }

    internal static async Task UntilAsync(Func<bool> is_)
    {
        for (var i = 0; i < 100 && !is_(); i++) await Task.Delay(100);
    }

    internal static async Task UntilAsync(Func<Task<bool>> is_)
    {
        for (var i = 0; i < 100 && !await is_(); i++) await Task.Delay(100);
    }

    internal static int FreePort()
    {
        using var any = new TcpListener(IPAddress.Loopback, 0);
        any.Start();
        return ((IPEndPoint)any.LocalEndpoint).Port;
    }

    private static async Task<bool> ListensAsync(int port)
    {
        using var tcp = new TcpClient();
        try { await tcp.ConnectAsync(IPAddress.Loopback, port); return true; }
        catch (SocketException) { return false; }
    }

    /// <summary>What a caller who does not care whose key it is gets.</summary>
    private static async Task<(HttpStatusCode Status, string Text)> RawAsync(int port, HttpMethod method, string path, string body = "{ nonsense")
    {
        using var http = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
        using var request = new HttpRequestMessage(method, $"https://127.0.0.1:{port}{path}");
        if (method == HttpMethod.Post) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<int> LoggedAsync(World w)
    {
        await using var db = await w.OpenAsync();
        return await db.AppErrors.CountAsync();
    }

    /// <summary>One address that opens connection after connection has only so many of them.</summary>
    private static async Task CrowdAsync(int port)
    {
        var crowd = new List<TcpClient>();
        var closed = 0;
        try
        {
            for (var i = 0; i < 30; i++)
            {
                var tcp = new TcpClient();
                try
                {
                    await tcp.ConnectAsync(IPAddress.Loopback, port);
                    crowd.Add(tcp);
                }
                // Hung up on before the connecting was even over, which Linux says here and not afterwards.
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { tcp.Dispose(); closed++; }
            }
            await Task.Delay(300);
            foreach (var tcp in crowd)
                try { if (tcp.Client.Poll(0, SelectMode.SelectRead) && tcp.Client.Receive(new byte[1], SocketFlags.Peek) == 0) closed++; }
                catch (SocketException) { closed++; }
        }
        finally { foreach (var tcp in crowd) tcp.Dispose(); }
        Check("of thirty connections of one stranger some are left open, and the rest are not", closed is >= 14 and < 30, $"{closed} closed");
        await Task.Delay(300);
    }

    private static async Task<bool> SpeaksPlainlyAsync(int port)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try { await http.GetStringAsync($"http://127.0.0.1:{port}{CompanionApi.Hello}"); return true; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
    }

    /// <summary>Something else at an address the PC once had: it speaks TLS too, with a key of its own.</summary>
    private sealed class Impostor : IAsyncDisposable
    {
        private readonly TcpListener _at = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _heard;

        public int Port => ((IPEndPoint)_at.LocalEndpoint).Port;
        public int Heard => _heard;

        public Impostor()
        {
            _at.Start();
            _loop = Task.Run(async () =>
            {
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var made = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=EVE Console", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(made.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12), null);
                while (!_stop.IsCancellationRequested)
                {
                    using var tcp = await _at.AcceptTcpClientAsync(_stop.Token);
                    try
                    {
                        await using var tls = new SslStream(tcp.GetStream());
                        await tls.AuthenticateAsServerAsync(certificate);
                        _heard += await tls.ReadAsync(new byte[1000], _stop.Token);
                    }
                    catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { /* hung up on, as it should be */ }
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { await _loop; } catch (OperationCanceledException) { /* told to stop */ }
            _at.Stop();
            _stop.Dispose();
        }
    }
}
