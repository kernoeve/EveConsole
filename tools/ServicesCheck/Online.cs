using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The online services of eveconsole.com as the app uses them: what it sends and reads held to the
/// services' own description (online-api.json, made from openapi.yaml in the eveconsole-services
/// repository by "npm run contract"), the offer to set them up, comments and shared documents,
/// folders and who may add to them, servers other than eveconsole.com's, refusals, saying the app is
/// running, and what is left out of a layout shared with everybody.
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
        await FoldersAsync(community, fake);
        await ServersAsync(world.Get<OnlineServers>(), online, prefs, world.Get<SharedFits>(), fake);
        await ServerSetupChecks.RunAsync(world);
        await RefusalsAsync(world, online, community, prefs, fake);
        await PresenceAsync(online, world, prefs, fake);
        await ChatChecks.RunAsync(world, fake);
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
            (typeof(ServerAnswer), "Server"), (typeof(OnlineReaction), "Reaction"), (typeof(ReactionsAnswer), "Reactions"), (typeof(FolderRules), "FolderRules"), (typeof(OnlineFolder), "Folder"), (typeof(FolderList), "Folders"), (typeof(GroupName), "GroupName"),
            (typeof(GroupMember), "GroupMember"), (typeof(OnlineGroup), "Group"), (typeof(GroupList), "Groups"),
            (typeof(ChatState), "Chat"), (typeof(ChatSettings), "ChatSettings"), (typeof(ChatLimits), "ChatLimits"), (typeof(ChatRules), "ChatRules"), (typeof(ChatChannel), "ChatChannel"), (typeof(ChatDirect), "ChatDirect"),
            (typeof(ChatImage), "ChatImage"), (typeof(ChatReaction), "ChatReaction"), (typeof(ChatMessage), "ChatMessage"), (typeof(ChatPage), "ChatPage"), (typeof(ChatChanges), "ChatChanges"), (typeof(ChatRead), "ChatRead"),
            (typeof(ChatTold), "ChatTold"), (typeof(ChatThread), "ChatThread"), (typeof(ChatThreads), "ChatThreads"), (typeof(ChatPeople), "ChatPeople"), (typeof(ChatBlocks), "ChatBlocks"), (typeof(ChatBlocked), "ChatBlocked"),
            (typeof(ChatMuted), "ChatMuted"), (typeof(ChatMutes), "ChatMutes"), (typeof(ChatSeenMessage), "ChatSeenMessage"), (typeof(ChatVersion), "ChatVersion"), (typeof(ChatSeen), "ChatSeen"), (typeof(ChatReport), "ChatReport"),
            (typeof(ChatReported), "ChatReported"), (typeof(ChatReports), "ChatReports"), (typeof(ChatDecided), "ChatDecided"),
        ];
        (Type Ours, string Theirs)[] sent =
        [
            (typeof(NewComment), "NewComment"), (typeof(CommentEdit), "CommentEdit"), (typeof(NewDocument), "NewDocument"), (typeof(DocumentEdit), "DocumentEdit"),
            (typeof(ReportRequest), "ReportRequest"), (typeof(PresenceRequest), "PresenceRequest"),
            (typeof(DocumentMove), "Move"), (typeof(LinkIcon), "LinkIcon"), (typeof(ReactionSet), "ReactionSet"), (typeof(FolderSet), "NewFolder"), (typeof(FolderSet), "FolderEdit"), (typeof(GroupSet), "NewGroup"), (typeof(GroupSet), "GroupEdit"),
            (typeof(ChatSettingsEdit), "ChatSettingsEdit"), (typeof(ChatChannelEdit), "ChatChannelEdit"), (typeof(ChatWith), "ChatWith"), (typeof(NewChatMessage), "NewChatMessage"), (typeof(ChatEdit), "ChatEdit"),
            (typeof(ChatReadSet), "ChatReadSet"), (typeof(ChatTyping), "ChatTyping"), (typeof(ChatBlock), "ChatBlock"), (typeof(ChatMute), "ChatMute"), (typeof(ChatDecision), "ChatDecision"),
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
        SameValues(schemas, "AddRule", typeof(FolderAdd));
        Same("the kinds of group member", schemas.GetProperty("GroupMember").GetProperty("properties").GetProperty("kind"), typeof(GroupMemberKind));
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
        // One that is left out when null is never sent as null.
        if (property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition == JsonIgnoreCondition.WhenWritingNull && !Fits(property.PropertyType, true, described, schemas, names))
            nullable = false;
        return Fits(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, nullable, described, schemas, names);
    }

    private static bool Fits(Type ours, bool nullable, JsonElement described, JsonElement schemas, Dictionary<string, Type> names)
    {
        // Something or null.
        if (described.TryGetProperty("anyOf", out var either))
        {
            var something = either.EnumerateArray().Where(e => !e.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != "null").ToList();
            return nullable && something.Count == 1 && either.GetArrayLength() == 2 && Fits(ours, false, something[0], schemas, names);
        }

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
            "object"  => ours.IsGenericType && ours.GetGenericArguments() is [var key, var value] && key == typeof(string) && Fits(value, false, schema.GetProperty("additionalProperties"), schemas, names),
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
        Check("calls: nearly all of them were made", made.Count >= 48, string.Join(", ", made));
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
            Check("list: the next page, and the last", second.Comments.Single() is { Mine: false } c && c with { Reactions = null } == theirs with { Reactions = null } && second.NextCursor is null);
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
        Check("shared fits: all there are", await shared.NewestAsync() is { More: false, Error: null, Fits: [{ Document.Title: "Harness Fit", Ship: 587 }] });
        for (var i = 0; i < 6; i++)
            fake.AddDocument(new NewDocument(OnlineDocumentType.Fit, $"Newer {i}", "[Rifter, Newer]", [], [new(OnlineSubject.Type, 588)]), Other, DateTimeOffset.UtcNow.AddMinutes(i));
        Check("shared fits: only so many of the newest, and said", await shared.NewestAsync() is { More: true, Fits.Count: 4 } newest && newest.Fits.All(f => f.Document.Id != fit.Id));
        Check("shared fits: one not listed is found by its title", (await shared.FindAsync("harness")).Any(f => f.Document.Id == fit.Id && f.Reference == fit.Id));
        fake.Refuse = (500, "internal");
        Check("shared fits: why there are none", await shared.NewestAsync() is { Fits.Count: 0, Error.Length: > 0 });
        fake.Refuse = null;
        fake.RemoveDocuments(d => d.Title.StartsWith("Newer", StringComparison.Ordinal));
    }

    private static async Task SiteIconsAsync()
    {
        var page = new Uri("https://site.invalid/guides/one");
        string Of(string html) => string.Join("|", SiteIcons.Named(html, page).Select(u => u.AbsoluteUri));
        Equal("a site's icon: the smallest that is big enough, the others after", "https://cdn.invalid/48.png|https://site.invalid/144.png|https://site.invalid/guides/16.png|https://site.invalid/touch.png", Of("""
            <link rel="stylesheet" href="/a.css"><link rel="mask-icon" href="/mask.svg"><link rel="icon" type="image/svg+xml" href="/logo.svg">
            <link rel="apple-touch-icon" href="/touch.png"><link rel="shortcut icon" sizes="16x16" href="16.png">
            <LINK href='/144.png' sizes='144x144' rel='icon'><link rel=icon sizes=48x48 href=//cdn.invalid/48.png>
            """));
        Equal("a site's icon: only from the web", "", Of("<link rel=icon href='file:///c:/x.png'><link rel=icon href='data:image/png;base64,AAAA'><link rel=icon>"));

        var fetch = SiteIcons.Fetch;
        SiteIcons.Fetch = (url, _, _) => Task.FromResult<byte[]?>(url == page.AbsoluteUri ? "<link rel=icon href=/damaged.png>"u8.ToArray() : System.Text.Encoding.UTF8.GetBytes(url));
        try
        {
            Equal("a site's icon: one that cannot be read leaves the next", "https://site.invalid/favicon.ico",
                await SiteIcons.FindAsync(page, bytes => System.Text.Encoding.UTF8.GetString(bytes) is var at && at.Contains("damaged", StringComparison.Ordinal) ? throw new InvalidOperationException("damaged") : at));
        }
        finally { SiteIcons.Fetch = fetch; }
    }

    // ── Folders ──────────────────────────────────────────────────────────────

    private static async Task FoldersAsync(CommunityService community, FakeOnline fake)
    {
        // As a member: what the admins made, and what of it is open.
        var guides  = fake.AddFolder("Guides", FolderAdd.Everyone);
        var corp    = fake.AddFolder("Leadership", FolderAdd.Admins);
        var inside  = fake.AddFolder("Ships", null, guides.Id);
        var list    = (await community.FoldersAsync()).Value!;
        Check("folders: each says whether I may add", list is { MayManage: false, Folders.Count: 3 } && list.Folders.Single(f => f.Id == guides.Id).MayAdd && !list.Folders.Single(f => f.Id == corp.Id).MayAdd);
        Check("folders: one that says nothing goes by the one above", list.Folders.Single(f => f.Id == inside.Id) is { Own.Add: null, Add: FolderAdd.Everyone, MayAdd: true });

        NewDocument page = new(OnlineDocumentType.Link, "Harness Page", "A few words", [], [Ship], "https://example.invalid/page?a=1&b=2", guides.Id);
        var link = (await community.ShareAsync(page)).Value!;
        Check("a page elsewhere: its address and words come back", link is { Type: OnlineDocumentType.Link, Url: "https://example.invalid/page?a=1&b=2", Body: "A few words", MayEdit: true } && link.FolderId == guides.Id);
        Check("a page elsewhere: one with no address is refused", await community.ShareAsync(page with { Url = "not a page" }) is { Code: "bad_address" });
        Check("a folder that is closed: refused", await community.ShareAsync(page with { FolderId = corp.Id }) is { Code: "folder_closed" });
        await community.ShareAsync(new NewDocument(OnlineDocumentType.Article, "Not in a folder", "x", [], []));
        Equal("the tree: only what is in a folder", "Harness Page", string.Join("|", (await community.BrowsableAsync()).Value!.Select(d => d.Title)));
        Equal("my articles: pages elsewhere are among them", 2, (await community.MyArticlesAsync()).Value!.Count);

        // ⚠️ A change says nothing of the folder, so that one made by an older build leaves it alone.
        var changed = (await community.EditDocumentAsync(link, new DocumentEdit("Harness Page", "Other words", [], [Ship], link.Version, link.Url))).Value!;
        Check("a change: the folder stays, and is not sent", changed.FolderId == guides.Id && !World.Web.Seen.Last(s => s is { Method: "PUT", Route: "v1/documents/{}" }).Body.Contains("folderId", StringComparison.Ordinal));
        Check("linked to one more thing: the address stays", (await community.LinkAsync(link.Id, Place)).Value is { Url: "https://example.invalid/page?a=1&b=2", Subjects.Count: 2 });
        Check("a page's icon: none to begin with", (await community.BrowsableAsync()).Value!.Single() is { Icon: null });
        await community.SetIconAsync(link.Id, "bm90LXJlYWxseS1hLXBpY3R1cmU=");
        Check("a page's icon: the list gives the picture, not its name", (await community.BrowsableAsync()).Value!.Single() is { Icon: "bm90LXJlYWxseS1hLXBpY3R1cmU=" });
        await SiteIconsAsync();
        Check("a reaction: put there, and taken back", (await community.ReactAsync(link.Id, "👍", true)).Value is { Reactions: [{ Emoji: "👍", Count: 1, Mine: true }] }
            && (await community.DocumentAsync(link.Id)).Value is { Reactions.Count: 1 } && (await community.ReactAsync(link.Id, "👍", false)).Value is { Reactions.Count: 0 });
        Check("moved: to another folder", (await community.MoveAsync(changed, inside.Id)).Value!.FolderId == inside.Id);
        Check("moved: out of them all, said as null", (await community.MoveAsync(changed, null)).Value is { FolderId: null } && World.Web.Seen.Last().Body == "{\"folderId\":null}");

        Check("a member: may not make a folder", await community.SaveFolderAsync(null, new("Mine", null, 0, null, [], null)) is { Code: "not_admin" });
        Check("a member: may not read the groups", await community.GroupsAsync() is { Code: "not_admin" });

        // As who runs it.
        fake.IAmAdmin = true;
        var told = 0;
        void Note(IReadOnlyList<OnlineSubject> _) => told++;
        community.Changed += Note;
        var group = (await community.SaveGroupAsync(null, new GroupSet("Leaders", []))).Value!;
        var made  = (await community.SaveFolderAsync(null, new FolderSet("Doctrine", null, 0, FolderAdd.Groups, [group.Id], true))).Value!;
        Check("admin: a folder for one group", made is { Add: FolderAdd.Groups, SharedEdit: true, Groups: [{ Name: "Leaders" }] } && (await community.FoldersAsync()).Value!.MayManage);
        Check("admin: a group a folder is left to stays", await community.RemoveGroupAsync(group.Id) is { Code: "in_use" });
        Check("admin: somebody is put in it", (await community.SaveGroupAsync(group.Id, new GroupSet("Leaders", [new(GroupMemberKind.Character, fake.Me.Id)]))).Value is { Members: [{ Kind: GroupMemberKind.Character }] });
        fake.IAmAdmin = false;
        Check("in the group: may add there", (await community.FoldersAsync()).Value!.Folders.Single(f => f.Id == made.Id).MayAdd);
        fake.IAmAdmin = true;
        Check("admin: a folder is changed", (await community.SaveFolderAsync(made.Id, new FolderSet("Doctrines", guides.Id, 1, null, [], null))).Value is { Name: "Doctrines", Add: FolderAdd.Everyone });
        Check("admin: one with a folder inside is not deleted", await community.RemoveFolderAsync(guides.Id) is { Code: "not_empty", Error.Length: > 0 });
        Check("admin: an empty one is", (await community.RemoveFolderAsync(made.Id)).Ok && (await community.RemoveGroupAsync(group.Id)).Ok);
        Equal("admin: each change of a folder is told", 3, told);
        community.Changed -= Note;
        fake.IAmAdmin = false;
        await community.RemoveAllMineAsync();
    }

    // ── Other servers ────────────────────────────────────────────────────────

    private static async Task ServersAsync(OnlineServers servers, OnlineServices online, AppPreferencesService prefs, SharedFits shared, FakeOnline fake)
    {
        (string Typed, string? Address)[] addresses =
        [
            ("guides.example.invalid", "https://guides.example.invalid/"), (" HTTPS://Guides.Example.Invalid/some/page?x=1 ", "https://guides.example.invalid/"),
            ("https://guides.example.invalid:8443", "https://guides.example.invalid:8443/"), ("http://localhost:8787", "http://localhost:8787/"),
            ("http://guides.example.invalid", null), ("https://eveconsole.com@guides.example.invalid", null), ("ftp://guides.example.invalid", null), ("", null), ("https://", null),
        ];
        foreach (var (typed, address) in addresses) Equal($"address: '{typed}'", address, OnlineServers.AddressOf(typed));

        const string host = "guides.example.invalid", elsewhere = "other.example.invalid";
        var theirs = new FakeOnline(host, "harness-other-key");
        theirs.Install(World.Web);
        var changes = 0;
        void Count() => changes++;
        servers.Changed += Count;

        // ⚠️ The one that matters: a server that names another's EVE application could be signed in there as the user.
        theirs.Server = theirs.Server with { EveClientId = OnlineServer.EveConsole.ClientId.ToUpperInvariant() };
        Check("add: one with eveconsole.com's application is refused", await servers.AddAsync(host) is { Ok: false } borrowed && borrowed.Error == Localization.CommunityText.ServerBorrowed);
        theirs.Server = theirs.Server with { EveClientId = "harness-client", Protocol = 2 };
        Check("add: one that needs a newer build is refused", (await servers.AddAsync(host)).Error == Localization.CommunityText.ServerNewer);
        theirs.Server = theirs.Server with { Protocol = 0 };
        Check("add: one that is something else is refused", (await servers.AddAsync(host)).Error == Localization.CommunityText.ServerNotOne);
        theirs.Server = theirs.Server with { Protocol = 1, Name = new string('x', 100_000) };
        Check("add: one with an answer far too long is refused, unread", (await servers.AddAsync(host)).Error == Localization.CommunityText.ServerNotOne);
        Check("add: eveconsole.com is there already", (await servers.AddAsync("api.eveconsole.com")).Error == Localization.CommunityText.ServerKnown);
        Check("add: no plain http", (await servers.AddAsync("http://" + host)).Error == Localization.CommunityText.ServerBadAddress);
        Check("add: none of those was kept", (await servers.AllAsync()).Count == 1 && changes == 0);

        theirs.Server = new ServerAnswer(" Harness\nCorporation  " + new string('x', 90), "0.3.0", 1, "harness-client", false);
        var added = (await servers.AddAsync(host)).Value!;
        Check("add: its name on one line, and not a page of it", added.Server.Name.StartsWith("Harness Corporation x", StringComparison.Ordinal) && added.Server.Name.Length == 60);
        Check("add: kept, and told", (await servers.AllAsync()) is [{ Server.IsEveConsole: true }, var kept] && kept == added && changes == 1);
        Check("add: twice is said", (await servers.AddAsync($"https://{host}/")).Error == Localization.CommunityText.ServerKnown);

        var second = new FakeOnline(elsewhere, "harness-third-key") { Server = theirs.Server with { Name = "Another" } };
        second.Install(World.Web);
        Check("add: one with an added server's application is refused", (await servers.AddAsync(elsewhere)).Error == Localization.CommunityText.ServerBorrowed);

        // Each has its own sign-in, and is sent its own key.
        Check("sign-in: that of eveconsole.com is not for the other", await online.AccountAsync() is not null && await added.Online.AccountAsync() is null && (await servers.SignedInAsync()).Count == 1);
        Check("sign-in: nothing is asked of it before", await added.Community.CommentsAsync(Ship) is { Code: OnlineServices.NotSignedIn });
        await theirs.SignInAsync(prefs);
        Check("sign-in: to both", (await servers.SignedInAsync()).Count == 2);
        List<(ServerConnection On, OnlineSubject About)> told = [];
        void Note(ServerConnection on, IReadOnlyList<OnlineSubject> about) => told.AddRange(about.Select(a => (on, a)));
        servers.ContentChanged += Note;
        var before = fake.Comments.Count;
        await added.Community.PostCommentAsync(Ship, "For us alone");
        servers.ContentChanged -= Note;
        Check("posted: on the one server only", theirs.Comments.Single().Body == "For us alone" && fake.Comments.Count == before);
        Check("posted: told with where", told.SequenceEqual([(added, Ship)]));

        var fit  = theirs.AddDocument(new NewDocument(OnlineDocumentType.Fit, "Corporation Fit", "[Rifter, Corporation Fit]", [], [Ship]), Other, DateTimeOffset.UtcNow);
        var mine = (await shared.NewestAsync()).Fits.Single(f => f.Document.Id == fit.Id);
        Check("shared fits: of every server, each read from its own", (await shared.NewestAsync()).Fits.Count == 2 && mine.Reference == $"{fit.Id}@https://{host}/"
                                                                       && (await shared.ReadAsync(mine.Reference)).Value is { Body: "[Rifter, Corporation Fit]" });
        Check("a reference to a server not known here: nothing", await servers.FindAsync("abc@https://unknown.example.invalid/") is null);

        // Asked again before a sign-in: its application may have changed since.
        theirs.Server = new ServerAnswer("Renamed", "0.3.1", 1, "harness-client-2", true);
        var again = (await servers.RefreshAsync(added)).Value!;
        Check("asked again: what it says now", again.Server is { Name: "Renamed", ClientId: "harness-client-2", Open: true } && (await servers.AllAsync())[1] == again && await again.Online.AccountAsync() is not null);
        theirs.Server = theirs.Server with { EveClientId = OnlineServer.EveConsole.ClientId };
        Check("asked again: one that took another's application since is refused", (await servers.RefreshAsync(again)).Error == Localization.CommunityText.ServerBorrowed);

        await servers.RemoveAsync(again);
        Check("removed: signed out there and forgotten, eveconsole.com untouched", (await servers.AllAsync()).Count == 1 && await again.Online.AccountAsync() is null && await online.AccountAsync() is not null
                                                                                 && World.Web.Seen.Any(s => s.Host == host && s.Route == "v1/auth/sign-out"));
        await servers.RemoveAsync(servers.EveConsole);
        Check("removed: never eveconsole.com's own", (await servers.AllAsync()).Count == 1 && await online.AccountAsync() is not null);
        servers.Changed -= Count;
    }

    // ── Refusals ─────────────────────────────────────────────────────────────

    private static async Task RefusalsAsync(World world, OnlineServices online, CommunityService community, AppPreferencesService prefs, FakeOnline fake)
    {
        string[] codes = ["daily_limit", "not_found", "changed", "empty", "no_title", "too_long", "too_many_links", "bad_tags", "outside_picture", "not_a_fit",
                          "not_member", "folder_closed", "bad_folder", "bad_address", "not_admin", "not_empty", "in_use", "too_many"];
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
        var container = new ControlOptions { ContainerTools = [new ContainerTool { ToolId = "overview", Layout = "my-own-layout" }, new ContainerTool { ToolId = PanelControls.WebPageTool, Address = "https://private.invalid/", Name = "Ours" }] };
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
        Check("shared layout: no web page of one's own", !text.Contains("private.invalid", StringComparison.Ordinal) && !text.Contains("Ours", StringComparison.Ordinal), text);
        Has("shared layout: its panels keep their names", text, "Harness Panel");
        Check("shared layout: the one on screen keeps its own", options is { MumbleServerId: 7, GroupChatRoom.Length: > 0 } && container.ContainerTools is [{ Layout: "my-own-layout" }, { Address: "https://private.invalid/" }]);
    }
}
