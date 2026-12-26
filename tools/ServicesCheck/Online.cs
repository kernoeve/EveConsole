using System.Reflection;
using System.Text.Json;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The online services of eveconsole.com as the app uses them: what it sends and reads held to the
/// services' own description (online-api.json, made from openapi.yaml in the eveconsole-web
/// repository by "npm run contract"), the offer to set them up, comments and shared documents,
/// refusals, saying the app is running, and what is left out of a layout shared with everybody.
/// </summary>
internal static class OnlineChecks
{
    private static readonly OnlineSubject Ship = new(OnlineSubject.Type, 587), Place = new(OnlineSubject.System, 30_000_001);
    private static readonly OnlineCharacter Other = new(95_000_002, "Harness Reader");

    public static async Task RunAsync(World world)
    {
        var fake = new FakeOnline();
        fake.Install(World.Web);
        var online    = world.Get<OnlineServices>();
        var community = world.Get<CommunityService>();
        var prefs     = world.Get<AppPreferencesService>();

        var api = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "online-api.json"))).RootElement;
        Shapes(api.GetProperty("components").GetProperty("schemas"));

        await OfferAsync(online, prefs, fake);
        await CommentsAsync(community, prefs, fake);
        await DocumentsAsync(community, world.Get<SharedFits>(), fake);
        await RefusalsAsync(world, online, community, prefs, fake);
        await PresenceAsync(online, world, prefs, fake);
        await LayoutAsync();
        Calls(api.GetProperty("paths"));
    }

    // ── The description ──────────────────────────────────────────────────────

    private static void Shapes(JsonElement schemas)
    {
        (Type Ours, string Theirs)[] read =
        [
            (typeof(OnlineSubject), "Subject"), (typeof(OnlineCharacter), "Character"), (typeof(SubjectCount), "SubjectCount"), (typeof(SubjectCounts), "SubjectCounts"),
            (typeof(OnlineComment), "Comment"), (typeof(CommentPage), "CommentPage"), (typeof(ListedDocument), "ListedDocument"), (typeof(OnlineDocument), "Document"),
            (typeof(DocumentPage), "DocumentPage"), (typeof(RemovedAnswer), "Removed"), (typeof(ReportedAnswer), "Reported"), (typeof(PresenceAnswer), "PresenceAnswer"),
        ];
        (Type Ours, string Theirs)[] sent =
        [
            (typeof(NewComment), "NewComment"), (typeof(CommentEdit), "CommentEdit"), (typeof(NewDocument), "NewDocument"), (typeof(DocumentEdit), "DocumentEdit"),
            (typeof(ReportRequest), "ReportRequest"), (typeof(PresenceRequest), "PresenceRequest"),
        ];
        var names = read.Concat(sent).ToDictionary(p => p.Theirs, p => p.Ours);

        foreach (var (ours, theirs) in read.Concat(sent))
        {
            var schema = schemas.GetProperty(theirs);
            var described = schema.GetProperty("properties").EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            var required  = schema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(e => e.GetString()!).ToHashSet() : [];
            var has = ours.GetProperties(BindingFlags.Public | BindingFlags.Instance).ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));

            Check($"{theirs}: every name of ours is one of theirs", has.Keys.All(described.ContainsKey), string.Join(", ", has.Keys.Except(described.Keys)));
            // What is read must be there to read; what is sent must hold all that is asked for.
            var must = read.Any(p => p.Theirs == theirs) ? has.Keys.Except(required) : required.Except(has.Keys);
            Check($"{theirs}: what is needed is promised", !must.Any(), string.Join(", ", must));
            foreach (var (name, property) in has.Where(p => described.ContainsKey(p.Key)))
                Check($"{theirs}.{name}: the same kind of value", Fits(property, described[name], schemas, names), $"{property.PropertyType.Name} against {described[name]}");
        }

        SameValues(schemas, "SubjectKind", typeof(OnlineSubject));
        SameValues(schemas, "DocumentType", typeof(OnlineDocumentType));
        var reason = schemas.GetProperty("ReportRequest").GetProperty("properties").GetProperty("reason");
        Same("the reasons for a report", reason.TryGetProperty("enum", out _) ? reason : Resolve(reason, schemas).Schema, typeof(ReportReason));
    }

    private static void SameValues(JsonElement schemas, string name, Type ours) => Same(name, schemas.GetProperty(name), ours);

    private static void Same(string name, JsonElement schema, Type ours)
    {
        var theirs = schema.GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).Order();
        var mine   = ours.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).Order();
        Equal($"{name}: the same values", string.Join(",", theirs), string.Join(",", mine));
    }

    private static (JsonElement Schema, string? Name) Resolve(JsonElement schema, JsonElement schemas)
    {
        if (!schema.TryGetProperty("$ref", out var link)) return (schema, null);
        var name = link.GetString()!.Split('/')[^1];
        return (schemas.GetProperty(name), name);
    }

    private static bool Fits(PropertyInfo property, JsonElement described, JsonElement schemas, Dictionary<string, Type> names)
    {
        var nullable = Nullable.GetUnderlyingType(property.PropertyType) is not null
                       || new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable;
        return Fits(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, nullable, described, schemas, names);
    }

    private static bool Fits(Type ours, bool nullable, JsonElement described, JsonElement schemas, Dictionary<string, Type> names)
    {
        var (schema, name) = Resolve(described, schemas);
        if (name is not null && names.TryGetValue(name, out var record)) return ours == record && !nullable;

        var type  = schema.GetProperty("type");
        var kinds = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(e => e.GetString()!).ToList() : [type.GetString()!];
        if (nullable != kinds.Remove("null")) return false;
        return kinds.Single() switch
        {
            "string"  => ours == typeof(string) || ours == typeof(DateTimeOffset),
            "integer" => ours == typeof(int) || ours == typeof(long),
            "boolean" => ours == typeof(bool),
            "array"   => ours.IsGenericType && Fits(ours.GetGenericArguments()[0], false, schema.GetProperty("items"), schemas, names),
            _         => false,
        };
    }

    /// <summary>Every call made in this section is one the description has.</summary>
    private static void Calls(JsonElement paths)
    {
        var described = paths.EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject().Select(m => $"{m.Name.ToUpperInvariant()} {System.Text.RegularExpressions.Regex.Replace(p.Name.TrimStart('/'), @"\{\w+\}", "{}")}"))
            .ToHashSet();
        var made = World.Web.Seen.Where(s => s.Host == FakeOnline.Host).Select(s => $"{s.Method} {s.Route}").ToHashSet();
        Check("calls: each is in the description", made.IsSubsetOf(described), string.Join(", ", made.Except(described)));
        Check("calls: none went unanswered", !World.Web.Unmatched.Keys.Any(k => k.Contains(FakeOnline.Host, StringComparison.Ordinal)));
        Check("calls: nearly all of them were made", made.Count >= 15, string.Join(", ", made));
    }

    // ── Offering it ──────────────────────────────────────────────────────────

    private static async Task OfferAsync(OnlineServices online, AppPreferencesService prefs, FakeOnline fake)
    {
        Check("offer: made while neither signed in nor declined", await online.ShouldOfferAsync());
        await online.DeclineAsync();
        Check("offer: a no is kept", !await online.ShouldOfferAsync());

        await prefs.SetAsync("online.declined", null);
        await fake.SignInAsync(prefs);
        Check("offer: not made once signed in", !await online.ShouldOfferAsync());
        Check("usage: read for the account", await online.UsageAsync() is { MaxUploadsPerDay: 100 });
        await online.SignOutAsync();
        Check("offer: signing out is an answer too", !await online.ShouldOfferAsync() && await online.AccountAsync() is null);
    }

    // ── Comments ─────────────────────────────────────────────────────────────

    private static async Task CommentsAsync(CommunityService community, AppPreferencesService prefs, FakeOnline fake)
    {
        Check("signed out: no count", await community.CountAsync(Ship) is null);
        var signedOut = await community.CommentsAsync(Ship);
        Check("signed out: says so, and nothing is sent", signedOut is { Ok: false, Code: OnlineServices.NotSignedIn, Error.Length: > 0 });
        await fake.SignInAsync(prefs);

        List<OnlineSubject> changed = [];
        void Note(IReadOnlyList<OnlineSubject> about) => changed.AddRange(about);
        community.Changed += Note;
        try
        {
            var theirs = fake.AddComment(Ship, Other, "Fits a scram & web? 50%+", DateTimeOffset.UtcNow.AddHours(-2));
            fake.RepeatCounts = true;
            var asked = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => community.CountAsync(Ship))));
            fake.RepeatCounts = false;
            Check("count: one comment, for all who ask at once, though it is sent twice", asked.All(c => c == new CommunityCount(1, 0)));
            Equal("count: another subject has none", new CommunityCount(0, 0), await community.CountAsync(new OnlineSubject(OnlineSubject.Type, 588)));
            Equal("count: one call for the whole kind", 1, World.Web.Seen.Count(s => s.Route == "v1/subjects/{}"));

            var mine = (await community.PostCommentAsync(Ship, "Ä & <b>ö</b>\nsecond line")).Value;
            Check("post: comes back as written", mine is { Mine: true, Body: "Ä & <b>ö</b>\nsecond line", EditedAt: null } && mine.Subject == Ship);
            Check("post: said to whoever shows it", changed.SequenceEqual([Ship]));
            Equal("post: counted at once", new CommunityCount(2, 0), await community.CountAsync(Ship));

            fake.PageSize = 1;
            var first = (await community.CommentsAsync(Ship)).Value!;
            Check("list: newest first, a page at a time", first.Comments.Single().Id == mine!.Id && first.NextCursor is not null);
            var second = (await community.CommentsAsync(Ship, first.NextCursor)).Value!;
            Check("list: the next page, and the last", second.Comments.Single() is { Mine: false } c && c == theirs && second.NextCursor is null);
            fake.PageSize = 50;

            Check("edit: marked as edited", (await community.EditCommentAsync(mine.Id, "Changed")).Value is { Body: "Changed", EditedAt: not null });
            Check("edit: somebody else's is refused", await community.EditCommentAsync(theirs.Id, "Mine now") is { Ok: false, Code: "not_found" });
            Check("report: sent with its reason and note", (await community.ReportAsync(theirs.Id, ReportReason.Spam, "again & again")).Value is { Reported: true }
                                                          && fake.Reports.Single() == (theirs.Id, new ReportRequest("spam", "again & again")));
            Check("remove: gone", (await community.RemoveCommentAsync(mine)).Value is { Removed: 1 } && fake.Comments.Single() == theirs);
        }
        finally { community.Changed -= Note; }
    }

    // ── Shared documents ─────────────────────────────────────────────────────

    private static async Task DocumentsAsync(CommunityService community, SharedFits shared, FakeOnline fake)
    {
        var fit = fake.AddDocument(new NewDocument(OnlineDocumentType.Fit, "Harness Fit", "[Rifter, Harness Fit]", ["pvp"], [Ship]), Other, DateTimeOffset.UtcNow.AddDays(-1));
        var article = (await community.ShareAsync(new NewDocument(OnlineDocumentType.Article, "Harness Guide & more", "# Hello", ["guide"], [Ship, Place]))).Value;
        Check("share: comes back whole", article is { Mine: true, Version: 1, Body: "# Hello" } && article.Subjects.SequenceEqual([Ship, Place]));
        Equal("share: counted for each subject", new CommunityCount(0, 1), await community.CountAsync(Place));

        async Task<string> Titles(DocumentQuery q) => string.Join("|", (await community.DocumentsAsync(q)).Value!.Documents.Select(d => d.Title));
        Equal("list: newest first", "Harness Guide & more|Harness Fit", await Titles(new()));
        Equal("list: by kind", "Harness Fit", await Titles(new(Type: OnlineDocumentType.Fit)));
        Equal("list: by subject", "Harness Guide & more", await Titles(new(Subject: Place)));
        Equal("list: mine", "Harness Guide & more", await Titles(new(Mine: true)));
        Equal("list: by tag", "Harness Fit", await Titles(new(Tag: "pvp")));
        Equal("list: by words, a sign in them kept", "Harness Guide & more", await Titles(new(Text: "guide & m")));

        Check("read: one, with its text", (await community.DocumentAsync(fit.Id)).Value is { Body: "[Rifter, Harness Fit]", Mine: false });
        var edited = (await community.EditDocumentAsync(article!, new DocumentEdit("New title", "Text", [], [Place], article!.Version))).Value;
        Check("edit: a version on", edited is { Title: "New title", Version: 2 });
        Check("edit: from an older version, refused in words", await community.EditDocumentAsync(article, new DocumentEdit("Older", "Text", [], [], article.Version)) is { Ok: false, Code: "changed", Error.Length: > 0 });
        var linked = (await community.LinkAsync(article.Id, Ship)).Value;
        Check("link: added, and nothing else changed", linked is { Title: "New title", Body: "Text", Version: 3 } && linked.Subjects.SequenceEqual([Place, Ship]));
        Check("link: a second time changes nothing", (await community.LinkAsync(article.Id, Ship)).Value is { Version: 3 });
        Check("link: somebody else's is refused", await community.LinkAsync(fit.Id, Place) is { Ok: false, Code: "not_found" });
        fake.PageSize = 1;
        var second = (await community.ShareAsync(new NewDocument(OnlineDocumentType.Article, "Second", "2", [], []))).Value!;
        Equal("my articles: every page, no fits", 2, (await community.MyArticlesAsync()).Value!.Count);
        await community.RemoveDocumentAsync(second);
        await SharedFitsAsync(shared, fake, fit);
        fake.PageSize = 50;
        Check("remove: gone", (await community.RemoveDocumentAsync(edited!)).Ok && await community.DocumentAsync(article.Id) is { Code: "not_found" });

        await community.PostCommentAsync(Place, "one");
        await community.ShareAsync(new NewDocument(OnlineDocumentType.Article, "two", "2", [], []));
        Check("remove all mine: both kinds, and nobody else's", (await community.RemoveAllMineAsync()).Value is { Removed: 2 } && fake.Documents.Single() == fit && fake.Comments.Count == 1);
    }

    /// <summary>The fits a picker lists: so many of the newest, and a search for what those leave out.</summary>
    private static async Task SharedFitsAsync(SharedFits shared, FakeOnline fake, OnlineDocument fit)
    {
        Check("shared fits: all there are", await shared.NewestAsync() is { More: false, Error: null, Fits: [{ Title: "Harness Fit" } only] } && SharedFits.ShipOf(only) == 587);
        for (var i = 0; i < 6; i++)
            fake.AddDocument(new NewDocument(OnlineDocumentType.Fit, $"Newer {i}", "[Rifter, Newer]", [], [new(OnlineSubject.Type, 588)]), Other, DateTimeOffset.UtcNow.AddMinutes(i));
        Check("shared fits: only so many of the newest, and said", await shared.NewestAsync() is { More: true, Fits.Count: 4 } newest && newest.Fits.All(f => f.Id != fit.Id));
        Check("shared fits: one not listed is found by its title", (await shared.FindAsync("harness")).Any(f => f.Id == fit.Id));
        fake.Refuse = (500, "internal");
        Check("shared fits: why there are none", await shared.NewestAsync() is { Fits.Count: 0, Error.Length: > 0 });
        fake.Refuse = null;
        fake.RemoveDocuments(d => d.Title.StartsWith("Newer", StringComparison.Ordinal));
    }

    // ── Refusals ─────────────────────────────────────────────────────────────

    private static async Task RefusalsAsync(World world, OnlineServices online, CommunityService community, AppPreferencesService prefs, FakeOnline fake)
    {
        string[] codes = ["daily_limit", "not_found", "changed", "empty", "no_title", "too_long", "too_many_links", "bad_tags", "outside_picture", "not_a_fit"];
        HashSet<string> said = [];
        foreach (var code in codes)
        {
            fake.Refuse = (400, code);
            var answer = await community.PostCommentAsync(Ship, "x");
            Check($"refused, {code}: words of our own", answer is { Ok: false, Error: { Length: > 0 } e } && answer.Code == code && !e.Contains("made-up", StringComparison.Ordinal) && said.Add(e), answer.Error ?? "");
        }
        fake.Refuse = (400, "something_new");
        Equal("refused, a code this build does not know: the service's words", "Refused by the made-up service.", (await community.PostCommentAsync(Ship, "x")).Error);

        fake.Refuse = (403, "banned");
        Check("banned: said, and still signed in", await community.PostCommentAsync(Ship, "x") is { Code: "banned" } && await online.AccountAsync() is not null);

        fake.Refuse = (401, "not_signed_in");
        var accountChanged = 0;
        void Count() => accountChanged++;
        online.AccountChanged += Count;
        Check("key refused: signed out here too", await community.CommentsAsync(Ship) is { Code: OnlineServices.NotSignedIn } && await online.AccountAsync() is null && accountChanged == 1);
        online.AccountChanged -= Count;
        fake.Refuse = null;
        await fake.SignInAsync(prefs);

        // An answer that is no answer: a page from something in between.
        await world.ClearAsync("AppErrorLog");
        World.Web.Arm("v1/comments", null, () => FakeResponse.Text("<html>captive portal</html>", "text/html"));
        Check("not JSON: an error, not a crash", await community.CommentsAsync(Ship) is { Ok: false, Error.Length: > 0, Code: null });
        Check("not JSON: in the error log", await UntilAsync(() => world.ReadAsync(db => db.AppErrors.AnyAsync(e => e.Source == nameof(OnlineServices)))));
    }

    // ── Saying the app is running ────────────────────────────────────────────

    private static async Task PresenceAsync(OnlineServices online, World world, AppPreferencesService prefs, FakeOnline fake)
    {
        var first = OnlinePresence.First;
        OnlinePresence.First = TimeSpan.FromMilliseconds(20);
        var presence = new OnlinePresence(online, world.Get<AppErrorLogger>());
        try
        {
            fake.NextInSeconds = 0;   // Told to call without a pause, it still leaves a minute.
            presence.Start();
            Check("presence: said, with the version", await Until(() => fake.Versions.Count == 1) && fake.Versions[0] == AppVersion.Number);
            await Task.Delay(400);
            Equal("presence: and then left alone", 1, fake.Versions.Count);

            // Signing out wakes it, and there is then nothing to say.
            await online.SignOutAsync();
            await Task.Delay(300);
            Equal("presence: silent once signed out", 1, fake.Versions.Count);
        }
        finally
        {
            await presence.StopAsync();
            OnlinePresence.First = first;
        }
        await fake.SignInAsync(prefs);
    }

    // ── A layout for everybody ───────────────────────────────────────────────

    private static async Task LayoutAsync()
    {
        // A chat docked in a panel, and a container inside the panel in its middle.
        var options   = new ControlOptions { MumbleServerId = 7, GroupChatRoom = "fleet@conference.example.invalid" };
        var container = new ControlOptions { ContainerTools = [new ContainerTool { ToolId = "overview", Layout = "my-own-layout" }] };
        var root = new LayoutArea
        {
            Content = AreaContent.Panel, Name = "Harness Panel",
            Inside = new LayoutArea
            {
                Docked = [new DockedPanel { Edge = DockEdge.Left, Control = nameof(PanelControlKind.GroupChatRoom), Options = options }],
                Content = AreaContent.Control, Control = "ToolContainer", Options = container,
            },
        };
        var text = await SharedLayout.WriteAsync("Harness Layout", root);
        Check("shared layout: no chat room in it", !text.Contains("example.invalid", StringComparison.Ordinal), text);
        Check("shared layout: no Mumble server in it", !text.Contains("umbleServerId\": 7", StringComparison.Ordinal) && !text.Contains("umbleServerId\":7", StringComparison.Ordinal), text);
        Check("shared layout: no name of a layout of one's own", !text.Contains("my-own-layout", StringComparison.Ordinal) && text.Contains("overview", StringComparison.Ordinal), text);
        Has("shared layout: its panels keep their names", text, "Harness Panel");
        Check("shared layout: the one on screen keeps its own", options is { MumbleServerId: 7, GroupChatRoom.Length: > 0 } && container.ContainerTools[0].Layout == "my-own-layout");
    }
}
