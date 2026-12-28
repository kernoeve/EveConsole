extern alias phone;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using EveConsole.Agent;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Irc;
using EveConsole.Services.Jabber;
using EveConsole.Services.Online;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>An item and what is said of it, the chat rooms, and the agent.</summary>
internal static partial class ScreenChecks
{
    private static readonly OnlineCharacter Ann = new(95_000_011, "Example Ann");
    private static ChatChannel _hall = null!;
    private static ChatMessage _asked = null!;

    private static async Task StartTalkingAsync(World w)
    {
        var (online, now) = (w.Online, AppClock.UtcNow);
        online.Others.Add(Ann);
        online.AddComment(new(OnlineSubject.Type, 587), Ann, "Sells best on Fridays.", now.AddHours(-3));
        _hall = online.AddChannel("hall", "Anything at all, politely");
        online.AddChannel("announcements", mayPost: false);
        _asked = online.Say(_hall.Id, Ann, "**Tonight** at 19:00, who is coming?\n- bring a *ship*\n- and friends", at: now.AddMinutes(-50));
        online.Say(_hall.Id, Ann, "I am, for one", thread: _asked.Id, at: now.AddMinutes(-40));
        online.Say(_hall.Id, Ann, $"<@{online.Me.Id}> and you?", at: now.AddMinutes(-30));
        online.Say(online.AddDirect(Ann), Ann, "a word, when you have time", at: now.AddMinutes(-10));

        await online.SignInAsync(w.Get<AppPreferencesService>());
        await w.Get<JabberService>().StartAsync();
        await w.Get<IrcService>().StartAsync();
        var chat = w.Get<EveChatService>();
        chat.Start();
        await PhoneChecks.UntilAsync(() => chat.Sessions is [{ Link: EveChatLink.Live, State: not null }]);
        Check("the made-up chat is connected to", chat.Sessions is [{ Link: EveChatLink.Live }]);
    }

    /// <summary>With more in it than a phone has room for, and a picture, for one that is held in the hand.</summary>
    internal static async Task TalkForAPhoneAsync(World w)
    {
        await StartTalkingAsync(w);
        for (var i = 1; i <= 25; i++) w.Online.Say(_hall.Id, Ann, $"line {i}");
        w.Online.Picture = Screenshot(2400, 1350);
        w.Online.Say(_hall.Id, Ann, "Look at this", images: [w.Online.AddPicture(2400, 1350)]);
    }

    private static List<TalkVm> Said(PhoneViewModel app) => [.. ((PageViewModel)app.Screen!).Items.OfType<TalkVm>()];
    private static string Words(PhoneViewModel app) => string.Join(" | ", Said(app).Select(t => $"{t.Who}: {t.Text} [{t.After}]"));

    private static async Task<ScreenViewModel> OpenAsync(PhoneViewModel app, string path)
    {
        app.ShowHome();
        app.Go(path);
        var screen = (ScreenViewModel)app.Screen!;
        await LoadedAsync(screen);
        return screen;
    }

    private static async Task SayAsync(ScreenViewModel screen, string text)
    {
        screen.Written = text;
        await screen.Send.RunAsync();
        await LoadedAsync(screen);
    }

    // ── Items ────────────────────────────────────────────────────────────────

    private static async Task ItemsAsync(World w, PhoneViewModel app)
    {
        var items = await OnAsync(app, "items");
        Check("before anything is looked for, the market's groups", items.Rows() is [{ Title: "Blueprints" }, { Title: "Ships" }], string.Join(" | ", items.Rows().Select(r => r.Title)));
        Shot("items-browse");
        await items.Choices[1].Choose.RunAsync();
        await LoadedAsync(items);
        Check("or the PC's quickbar, by name", items.Items is [RowVm { Title: "Tritanium" }, HeadingVm { Text: "Ships" }, RowVm { Title: "Rifter" }], string.Join(" | ", items.Rows().Select(r => r.Title)));
        Shot("items-quickbar");
        await items.Choices[0].Choose.RunAsync();
        await LoadedAsync(items);
        items.IsFinding = true;
        items.FindText = "rift";
        await UntilAsync(() => items.Rows() is [{ Title: "Rifter" }, ..]);
        Check("an item is found by part of its name", items.Rows() is [{ Title: "Rifter" }, { Title: "Rifter Blueprint" }], string.Join(" | ", items.Rows().Select(r => r.Title)));
        Shot("items-found");

        var ships = await OpenAsync(app, $"items/g{MadeUp.ShipMarket}");
        Check("a group shows the groups in it", ships is { Title: "Ships" } && ships.Rows() is [{ Title: "Frigates" }], string.Join(" | ", ships.Rows().Select(r => r.Title)));
        var frigates = await OpenAsync(app, $"items/g{MadeUp.FrigateMarket}");
        Check("and then its items", frigates is { Title: "Frigates" } && frigates.Rows() is [{ Title: "Rifter" }], string.Join(" | ", frigates.Rows().Select(r => r.Title)));

        var rifter = await OpenAsync(app, "items/587");
        var rows   = rifter.Rows();
        Check("it says how many of it there are, and that something is said of it", rows.Any(r => r is { Title: "Community", Value: "1" }) && rifter.Items.OfType<HeadingVm>().Any(h => h.Text.StartsWith("You have ", StringComparison.Ordinal)),
            string.Join(" | ", rifter.Items.OfType<HeadingVm>().Select(h => h.Text)) + " / " + string.Join(" | ", rows.Select(r => $"{r.Title} {r.Value}")));
        Shot("items-rifter");

        await rows.First(r => r.Title == "Community").Open.RunAsync();
        await LoadedAsync((ScreenViewModel)app.Screen!);
        Check("what others say of it is read", Said(app) is [{ Who: "Example Ann", Text: "Sells best on Fridays.", IsMine: false }], Words(app));
        await SayAsync((ScreenViewModel)app.Screen!, "And on Sundays.");
        await UntilAsync(() => Said(app).Count == 2);
        Check("and answered, once", w.Online.Comments.Count(c => c is { Body: "And on Sundays.", Subject: { Kind: "type", Id: 587 } }) == 1 && Said(app)[0] is { IsMine: true }, Words(app));
        Shot("items-talk");

        w.Online.Refuse = (429, "too_fast");
        var talk = (ScreenViewModel)app.Screen!;
        var saying = SayAsync(talk, "Too much?");
        await UntilAsync(() => app.Question is not null);
        await app.Yes.RunAsync();
        await saying;
        Check("what was refused stays to be sent again", talk.Written == "Too much?", talk.Written);
        w.Online.Refuse = null;
        app.Back();
    }

    // ── Chat ─────────────────────────────────────────────────────────────────

    private static async Task ChatAsync(World w, PhoneViewModel app)
    {
        var chat = await OnAsync(app, "chat");
        var rows = chat.Rows();
        RowVm Of(string name) => rows.First(r => r.Title == name);
        Check("every room and everybody written to is there", new[] { "Example Ann", "#hall", "#announcements", "Great hall", "#Trade" }.All(n => rows.Any(r => r.Title == n)), string.Join(" | ", rows.Select(r => $"{r.Title} {r.Value}")));
        Check("with what is unread, and being named stands out", Of("#hall") is { IsWarn: true } && Of("Great hall") is { Value: "2", IsWarn: true } && Of("#Trade") is { Value: "1", IsGood: true } && Of("#announcements").Value is null, string.Join(" | ", rows.Select(r => $"{r.Title} {r.Value} {r.IsWarn}")));
        Shot("chat-list");

        await Of("Great hall").Open.RunAsync();
        await LoadedAsync((ScreenViewModel)app.Screen!);
        Check("a Jabber room is read, what was deleted as such", Said(app) is [{ Text: "good evening" }, { IsWarn: true }, { Text: not "a slip of the tongue" }], Words(app));
        Check("not connected, nothing can be written", !((ScreenViewModel)app.Screen!).CanWrite);
        Check("and it is read on the PC too", (await w.Get<JabberService>().UnreadAsync()).All(u => u.Conversation.StartsWith("friend", StringComparison.Ordinal)));
        app.Back();

        await OpenAsync(app, "chat/irc-room|1|#trade");
        Check("so is an IRC channel", Said(app) is [{ Who: "seller" }, { Who: "* seller" }], Words(app));
        Shot("chat-irc");

        // ── EVEChat ──
        var hall = await OpenAsync(app, $"chat/eve-room|{EveChatService.IdOf(OnlineServer.EveConsole.Address)}|{_hall.Id}");
        Check("an EVEChat channel is read without its signs", Said(app) is [{ Who: "Example Ann", Text: "Tonight at 19:00, who is coming?\n• bring a ship\n• and friends", After: "1 reply" }, { IsWarn: true, Text: "@Harness Writer and you?" }], Words(app));
        await UntilAsync(() => w.Online.ReadUpTo(_hall.Id) > 0);
        Check("and the server is told so", w.Online.ReadUpTo(_hall.Id) > 0);
        await SayAsync(hall, "I will be there");
        await UntilAsync(() => Said(app).Any(t => t is { IsMine: true, Text: "I will be there" }));
        Check("something is said in it", w.Online.Said.Count(m => m.Body == "I will be there") == 1 && Said(app)[^1].IsMine, Words(app));
        Shot("chat-hall");
        w.Online.Say(_hall.Id, Ann, "good");
        await UntilAsync(() => Said(app).Any(t => t.Text == "good"));
        Check("and what comes in meanwhile shows by itself", Said(app)[^1].Text == "good", Words(app));

        await PicturesAsync(w, app);

        await Said(app).First(t => t.After == "1 reply").Open.RunAsync();
        var thread = (ScreenViewModel)app.Screen!;
        await LoadedAsync(thread);
        Check("a message opens its thread", Said(app).Count == 2 && Said(app)[1].Text == "I am, for one", Words(app));
        await SayAsync(thread, "me too");
        await UntilAsync(() => Said(app).Count == 3);
        Check("which is answered in it", w.Online.Said.Single(m => m.Body == "me too").ThreadId == _asked.Id, Words(app));
        Shot("chat-thread");

        var closed = await OpenAsync(app, $"chat/eve-room|{EveChatService.IdOf(OnlineServer.EveConsole.Address)}|{w.Online.Channels.Single(c => c.Name == "announcements").Id}");
        Check("where the user may not post, there is no line for it", !closed.CanWrite && closed.Empty.Length > 0);

        var list = await OnAsync(app, "chat");
        await list.Rows().First(r => r.Title == "Example Ann").Open.RunAsync();
        var direct = (ScreenViewModel)app.Screen!;
        await LoadedAsync(direct);
        await SayAsync(direct, "now is good");
        await UntilAsync(() => Said(app).Count == 2);
        Check("somebody is written to", Said(app) is [{ Text: "a word, when you have time" }, { IsMine: true, Text: "now is good" }], Words(app));
        app.ShowHome();
    }

    /// <summary>A screenshot, as large as they come, and what a phone makes of it.</summary>
    private static byte[] Screenshot(int width, int height)
    {
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(width, height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
        using var paint = new SkiaSharp.SKPaint();
        paint.Shader = SkiaSharp.SKShader.CreateLinearGradient(new(0, 0), new(width, height), [new(0xFF1B3A5C), new(0xFFB5762A)], SkiaSharp.SKShaderTileMode.Clamp);
        surface.Canvas.DrawRect(0, 0, width, height, paint);
        paint.Shader = null;
        for (var i = 0; i < 60; i++) { paint.Color = new((uint)(0xFF405060 + i * 2503)); surface.Canvas.DrawCircle(width * (i * 37 % 60) / 60f, height * (i * 23 % 60) / 60f, 20 + i, paint); }
        using var image = surface.Snapshot();
        using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static async Task PicturesAsync(World w, PhoneViewModel app)
    {
        w.Online.Picture = Screenshot(2400, 1350);
        w.Online.Say(_hall.Id, Ann, "", images: [w.Online.AddPicture(2400, 1350)]);
        w.Online.Say(_hall.Id, Ann, "and one that is gone", images: [new("not-there", "image/png", 10, 300, 200)]);
        await UntilAsync(() => Said(app) is [.., { Images: [{ Picture: not null }] }, { Images: [{ IsFailed: true }] }]);
        var (shown, lost) = (Said(app)[^2], Said(app)[^1]);
        Check("a picture is shown in the message, and no word in its place", shown is { HasText: false, Images: [{ Picture.PixelSize: { Width: 960, Height: 540 } }] }, $"{shown.Text} {shown.Images.Count} {shown.Images.FirstOrDefault()?.Picture?.PixelSize}");
        Check("one that cannot be had says so", lost is { Text: "and one that is gone", Images: [{ IsFailed: true, Picture: null }] }, Words(app));
        await SettleAsync();
        Shot("chat-pictures");

        var under = app.Screen;
        await shown.Images[0].Open.RunAsync();
        var whole = app.Screen as PictureViewModel;
        Check("tapped, it is there at once on a screen of its own", whole is { Picture: not null });
        await UntilAsync(() => whole is { IsLoading: false });
        Check("and then as large as it was sent", whole?.Picture?.PixelSize.Width == 2400, $"{whole?.Picture?.PixelSize}");
        await SettleAsync();
        Shot("chat-picture-whole");
        var zoom = Named<ZoomPicture>("Picture")!;
        var all  = zoom.Drawn;
        Check("all of it is seen", all.Width <= zoom.Bounds.Width + 0.5 && all.Height <= zoom.Bounds.Height + 0.5 && Math.Abs(all.Width / all.Height - 2400.0 / 1350) < 0.01, all.ToString());
        zoom.ZoomBy(6, all.TopLeft);
        Check("made larger, what was pointed at stays where it is", (zoom.Drawn.TopLeft - all.TopLeft) is var off && Math.Abs(off.X) < 0.5 && zoom.Drawn.Top <= all.Top + 0.5 && Math.Abs(zoom.Drawn.Width - all.Width * 6) < 0.5, zoom.Drawn.ToString());
        await SettleAsync();
        Shot("chat-picture-near");
        zoom.ZoomBy(0.01, default);
        Check("and made smaller, it is all there again and no less", zoom is { Zoom: 1 } && zoom.Drawn == all, zoom.Drawn.ToString());
        Check("the way back is to the conversation", app.Back() && app.Screen == under);

        // ── More than fits ──
        await SettleAsync();
        var scroll = _window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroll");
        double Left() => scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y;
        for (var i = 0; i < 25; i++) w.Online.Say(_hall.Id, Ann, i % 5 == 0 ? $"line {i}\nand more\nof it" : $"line {i}");
        await UntilAsync(() => Said(app)[^1].Text == "line 24");
        await SettleAsync();
        Check("more is said, and the end of it is what is seen", scroll.Extent.Height > 2000 && Left() < 1, $"{Left()} of {scroll.Extent.Height}");
        Shot("chat-end");
        scroll.Offset = new(0, scroll.Offset.Y - 900);
        await SettleAsync();
        w.Online.Say(_hall.Id, Ann, "while reading what was before");
        await UntilAsync(() => Said(app)[^1].Text == "while reading what was before");
        await SettleAsync();
        Check("not to somebody who scrolled up", Left() > 500, $"{Left()}");
        await SayAsync((ScreenViewModel)app.Screen!, "here I am");
        await UntilAsync(() => Said(app)[^1].Text == "here I am");
        await SettleAsync();
        Check("who is back at the end when they say something", Left() < 1, $"{Left()}");
        var view = _window.GetVisualDescendants().OfType<PhoneView>().First();
        view.Above(new(0, 500, view.Bounds.Width, view.Bounds.Height - 500));
        await SettleAsync();
        var line = Named<TextBox>("Written")!;
        var foot = line.TranslatePoint(new(0, line.Bounds.Height), view)!.Value.Y;
        Check("with the keyboard open, the line one writes in is above it, and the end of what was said above that", foot is > 300 and <= 500 && Left() < 1, $"{foot} {Left()}");
        Shot("chat-keyboard");
        view.Above(default);
        await SettleAsync();
        Check("and down again when it closes", line.TranslatePoint(new(0, line.Bounds.Height), view)!.Value.Y > 650 && Left() < 1);
        var again = await OpenAsync(app, ((ScreenViewModel)app.Screen!).Path);
        await SettleAsync();
        scroll = _window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroll");
        Check("opened anew, it begins at the end", again.FromEnd && Left() < 1, $"{Left()} of {scroll.Extent.Height}");

        // What a phone asks that is not one of them.
        var ask = app.Client!;
        foreach (var of in new[] { "", "1", "1|../messages", "99|abc", "x|abc", "1|not-there" })
            await PhoneChecks.RefusedAsync($"\"{of}\" for a picture", CompanionProblem.Gone, () => ask.ImageAsync("chat", of, false));
        await PhoneChecks.RefusedAsync("one of a screen without any", CompanionProblem.Gone, () => ask.ImageAsync("orders", "1|abc", false));
        var small = Screenshot(400, 300);
        Check("a small one is sent as it is", ChatPictures.Smaller(small, 960) == small && ChatPictures.Smaller([1, 2, 3], 960) is [1, 2, 3]);
    }

    // ── The agent ────────────────────────────────────────────────────────────

    /// <summary>Not waiting for the answer, which has the screen loading until it is there.</summary>
    private static async Task AskItAsync(PhoneViewModel app, ScreenViewModel agent, string text)
    {
        var before = Said(app).Count;
        agent.Written = text;
        await agent.Send.RunAsync();
        await UntilAsync(() => Said(app).Count > before);
    }

    private static async Task AgentAsync(World w, PhoneViewModel app)
    {
        var off = await OnAsync(app, "agent");
        Check("with no agent set up, it says how to", off is { CanWrite: false, Items.Count: 0 } && off.Empty.Contains("Settings", StringComparison.Ordinal), off.Empty);

        var settings = new AgentSettings { Enabled = true, AgentName = "Example", ClaudeApiKey = FakeLlm.Key };
        settings.Models.Add(new ModelProfile { Id = "one", Name = "One", Provider = AgentProviderType.Claude, Model = FakeLlm.ClaudeLarge });
        settings.ConversationRole.ModelId = "one";
        w.Get<AgentService>().Configure(settings);

        var agent = await OnAsync(app, "agent");
        await agent.RefreshAsync();   // what it said a moment ago would do otherwise
        Check("set up, it can be asked", agent.CanWrite && agent.Items.Count == 0, $"{w.Get<LookUpConversation>().IsSetUp} {agent.Empty}");
        Shot("agent-hello");
        w.Models.Script(FakeLlm.AnthropicHost, Claude.Tool(Claude.NextId(), "query_database", """{"sql":"SELECT 6*7 AS answer"}"""), Claude.Text("You have 42 of them."));
        await AskItAsync(app, agent, "How many Rifters do I have?");
        await UntilAsync(() => Said(app) is [_, { Text: "You have 42 of them." }]);
        Check("it looks something up and answers", Said(app) is [{ IsMine: true, Text: "How many Rifters do I have?" }, { Who: "Example", Text: "You have 42 of them." }], Words(app));
        Shot("agent-answer");

        var sent = w.Models.Requests;
        Check("⚠️ with nothing but what looks things up", sent.All(r => r.ToolNames.Order(StringComparer.Ordinal).SequenceEqual(["describe_tables", "esi_call", "get_pilot_status", "query_database"])), string.Join(", ", sent[0].ToolNames));
        Check("knowing where it is read", sent.All(r => r.System.Contains("on the capsuleer's phone", StringComparison.Ordinal)));
        Check("the answer came from the PC's database", sent[^1].ToolResults is [{ Text: var found }] && found.Contains("42", StringComparison.Ordinal), string.Join(" ", sent[^1].ToolResults.Select(t => t.Text)));

        w.Models.Script(FakeLlm.AnthropicHost, Claude.Http(401, "authentication_error", "invalid x-api-key"));
        await AskItAsync(app, agent, "And Merlins?");
        await UntilAsync(() => Said(app) is [_, _, _, { } last] && last.Text != AgentText.StatusThinking);
        Check("a model that fails says so", Said(app)[^1].Text.Contains("invalid x-api-key", StringComparison.Ordinal), Words(app));
        Check("what was said before goes with the next question", w.Models.Requests[^1].Messages.Count == 3, $"{w.Models.Requests[^1].Messages.Count}");

        // ── Stopped, and started over ──
        using var hold = new ManualResetEventSlim();
        w.Models.Script(FakeLlm.AnthropicHost, r => { hold.Wait(TimeSpan.FromSeconds(20)); return Claude.Text("Too late.")(r); });
        var asked = w.Models.Count;
        await AskItAsync(app, agent, "Take your time.");
        await UntilAsync(() => w.Models.Count > asked);
        var talk = w.Get<LookUpConversation>();
        Check("while it answers, it says what it does", talk.Now.IsAnswering && Said(app).Count == 6 && Said(app)[^1].Text.Length > 0, Words(app));
        Check("and takes no second question", !talk.Ask("Another?"));
        await agent.Items.OfType<ButtonsVm>().Single().All[0].Do.RunAsync();
        hold.Set();   // the made-up model hears nothing of being stopped, as a real one's connection does
        await UntilAsync(() => !talk.Now.IsAnswering);
        Check("stopped, it says no more", !talk.Now.IsAnswering && talk.Now.Said.Count == 5, string.Join(" | ", talk.Now.Said.Select(m => m.Content)));
        talk.StartAgain();
        Check("started over, nothing is left of it", talk.Now is { Said.Count: 0, IsAnswering: false });

        // ── Its model down, the other one answers ──
        settings = settings.Clone();
        settings.OpenAiApiKey = FakeLlm.Key;
        settings.Models.Add(new ModelProfile { Id = "two", Name = "Two", Provider = AgentProviderType.OpenAI, Model = FakeLlm.OpenAiModel });
        settings.ConversationRole.FallbackId = "two";
        w.Get<AgentService>().Configure(settings);
        w.Models.Script(FakeLlm.AnthropicHost, Claude.Http(529, "overloaded_error", "Overloaded"));
        w.Models.Script(FakeLlm.OpenAiHost, OpenAi.Text("The other one here."));
        talk.Ask("Who is there?");
        await UntilAsync(() => !talk.Now.IsAnswering);
        Check("with its model down the other one answers, and says so first", talk.Now.Said is [_, { ToolsUsed: "model change" }, { Content: "The other one here." }], string.Join(" | ", talk.Now.Said.Select(m => m.Content)));
        talk.StartAgain();
        w.Models.Unused();
        app.ShowHome();
    }
}
