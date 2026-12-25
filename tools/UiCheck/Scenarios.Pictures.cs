using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using EveConsole.Services;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: pictures linked in chat (ChatPictureVm), fetched from a made-up picture server on
//  this machine. One on a chat server's own host loads without asking, sized to fit; one too
//  wide is read narrower; one elsewhere waits for a click; what is not a picture, or not there,
//  fails; one asked for twice at once is fetched once, and one seen before is not fetched again.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    // Guards the pictures in chat lines: a server's own pictures load as soon as they are shown,
    // others only once clicked, and never from this machine; every picture is sized to fit the line, a very wide one read at
    // a smaller size; a link that is not a picture, or gives nothing, says it failed; and the
    // pictures already fetched are kept, up to a limit, so a line shown again does not fetch.
    private static async Task ChatPicturesShown()
    {
        await using var own = new PictureServer();
        await using var other = new PictureServer();
        ChatPictures.AddHosts(() => [new EveConsole.Services.PictureHost("127.0.0.1", false, own.Port, "")]);
        string Own(string path) => $"http://127.0.0.1:{own.Port}/{path}";
        string Other(string path) => $"http://127.0.0.1:{other.Port}/{path}";
        var shown = 0;
        void Count() => shown++;
        ChatPictureVm.AnyShown += Count;
        // ⚠️ This program sends the app's web requests nowhere (Program.cs); a chat server's own
        // pictures are fetched from this machine, so for this scenario only, this machine is let through.
        var noNetwork = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9") { BypassProxyOnLocal = true };
        try
        {
            var links = ChatPictureVm.Of([Own("small.png"), Own("small.png"), Own("page.html"), "not a link", Other("small.png")]);
            Check.That(links.Select(l => l.Url).SequenceEqual([Own("small.png"), Other("small.png")]), $"the pictures among the links: {string.Join(", ", links.Select(l => l.Url))}");

            // The server's own: no click asked for, loaded once it is drawn.
            var small = links[0];
            Check.That(!small.NeedsClick && small.IsLoading && !small.IsShown && small.Host == "127.0.0.1", "a server's own picture asks for a click");
            Check.That(small.Picture is null, "a picture shown before it is fetched");
            if (await Ui.Expect(() => small.IsShown, "the server's own picture was not shown", 15))
                Check.That(small.Picture is not null && small.ShownWidth == 200 && small.ShownHeight == 100 && !small.IsLoading && !small.IsFailed,
                    $"the small picture shown at {small.ShownWidth} x {small.ShownHeight}");
            Check.Equal(1, shown, "pictures said to be shown");

            // Too big for the line: scaled to fit, keeping its shape; too wide to keep whole: read narrower.
            var wide = new ChatPictureVm(Own("wide.png"));
            _ = wide.Picture;
            if (await Ui.Expect(() => wide.IsShown, "the wide picture was not shown", 15))
            {
                Check.That(wide.Picture!.PixelSize.Width == 1280, $"the wide picture read {wide.Picture.PixelSize.Width} wide, not 1,280");
                Check.That(wide.ShownWidth == ChatPictureVm.MostWidth && wide.ShownHeight == 18, $"the wide picture shown at {wide.ShownWidth} x {wide.ShownHeight}");
            }
            var tall = new ChatPictureVm(Own("tall.png"));
            _ = tall.Picture;
            if (await Ui.Expect(() => tall.IsShown, "the tall picture was not shown", 15))
                Check.That(tall.ShownHeight == ChatPictureVm.MostHeight && tall.ShownWidth == 28, $"the tall picture shown at {tall.ShownWidth} x {tall.ShownHeight}");

            // Not a picture, or not there: failed.
            foreach (var (path, what) in new[] { ("broken.png", "a link that is not a picture"), ("missing.png", "a picture that is not there") })
            {
                var bad = new ChatPictureVm(Own(path));
                _ = bad.Picture;
                await Ui.Expect(() => bad.IsFailed && !bad.IsLoading && bad.Picture is null, $"{what} did not fail", 15);
            }

            // Asked for twice at once: fetched once. Seen before: not fetched again.
            var one = new ChatPictureVm(Own("twice.png"));
            var two = new ChatPictureVm(Own("twice.png"));
            _ = one.Picture;
            _ = two.Picture;
            await Ui.Expect(() => one.IsShown && two.IsShown, "a picture asked for twice was not shown twice", 15);
            Check.Equal(1, own.Served("/twice.png"), "fetches of a picture asked for twice at once");
            var again = new ChatPictureVm(Own("small.png"));
            _ = again.Picture;
            await Ui.Expect(() => again.IsShown, "a picture seen before was not shown again");
            Check.Equal(1, own.Served("/small.png"), "fetches of a picture seen before");

            // Kept up to a limit: past it the first ones are let go and fetched again.
            for (var i = 0; i < 81; i++)
            {
                var many = new ChatPictureVm(Own($"many{i}.png"));
                _ = many.Picture;
                if (!await Ui.Expect(() => many.IsShown, $"picture {i} of many was not shown", 15)) break;
            }
            var refetched = new ChatPictureVm(Own("small.png"));
            _ = refetched.Picture;
            await Ui.Expect(() => refetched.IsShown && own.Served("/small.png") == 2, $"a picture let go of was fetched {own.Served("/small.png")} time(s)", 15);

            // Elsewhere: asked for with a click first, never fetched from this machine unless allowed.
            var elsewhere = links[1];
            Check.That(elsewhere.NeedsClick && !elsewhere.IsLoading && elsewhere.ShowTip.Contains("127.0.0.1", StringComparison.Ordinal),
                $"a picture elsewhere: click {elsewhere.NeedsClick}, tip '{elsewhere.ShowTip}'");
            _ = elsewhere.Picture;
            await Ui.Settle(200);
            Check.That(other.Served("/small.png") == 0 && elsewhere.NeedsClick, "a picture elsewhere was fetched before it was clicked");
            elsewhere.Show();
            await Ui.Expect(() => elsewhere.IsFailed, "a picture on this machine, not a chat server's, was fetched", 15);
            Check.Equal(0, other.Served("/small.png"), "fetches from this machine when it is not allowed");
            elsewhere.Show();
            Check.That(elsewhere.IsFailed, "clicking a failed picture again did something");
            Check.That(!new ChatPictureVm(Other("small.png")).NeedsClick, "a picture clicked once asks again");
        }
        finally
        {
            HttpClient.DefaultProxy = noNetwork;
            ChatPictureVm.AnyShown -= Count;
        }
    }

    /// <summary>
    /// A made-up picture server on this machine: a 200 x 100 picture at any .png path, a wider
    /// and a taller one, words at broken.png and nothing at missing.png; it counts what it served.
    /// </summary>
    private sealed class PictureServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, int> _served = new(StringComparer.Ordinal);
        private readonly Task _loop;
        private static readonly byte[] Small = Png(200, 100), Wide = Png(2000, 100), Tall = Png(40, 400);

        public PictureServer()
        {
            _listener.Start();
            _loop = Task.Run(LoopAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Served(string path) { lock (_served) return _served.GetValueOrDefault(path); }

        private static byte[] Png(int width, int height)
        {
            using var picture = new RenderTargetBitmap(new PixelSize(width, height));
            using var stream = new MemoryStream();
            picture.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        }

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (Exception) { return; }
                _ = Task.Run(() => AnswerAsync(client));
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using var connection = client;
            try
            {
                var stream = connection.GetStream();
                var request = new StringBuilder();
                var buffer = new byte[4096];
                while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0) return;
                    request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }
                var path = request.ToString().Split(' ')[1];
                lock (_served) _served[path] = _served.GetValueOrDefault(path) + 1;
                // Asked for twice at once: answered slowly enough for both to be waiting.
                if (path == "/twice.png") await Task.Delay(300);
                var (status, body) = path switch
                {
                    "/missing.png" => ("404 Not Found", Array.Empty<byte>()),
                    "/broken.png" => ("200 OK", Encoding.ASCII.GetBytes("not a picture")),
                    "/wide.png" => ("200 OK", Wide),
                    "/tall.png" => ("200 OK", Tall),
                    _ => ("200 OK", Small),
                };
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: image/png\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _stop.Token);
                await stream.WriteAsync(body, _stop.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            try { await _loop; } catch (OperationCanceledException) { }
            _stop.Dispose();
        }
    }
}
