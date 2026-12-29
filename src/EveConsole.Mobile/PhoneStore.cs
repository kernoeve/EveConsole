using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using EveConsole.Companion;

namespace EveConsole.Mobile;

/// <summary>What the phone keeps: which EVE Console it belongs to, and what that last said, to show when it cannot be reached.
/// No secret is among it: the key is the system's (<see cref="IPhone.Key"/>).</summary>
public sealed class PhoneStore(string folder)
{
    private const string ServerFile = "server.json";

    public PairedServer? Server() => Read(ServerFile, CompanionJson.Default.PairedServer);
    public void Keep(PairedServer server) => Write(ServerFile, server, CompanionJson.Default.PairedServer);

    public NotifyWishes? Wishes() => Read("notify.json", CompanionJson.Default.NotifyWishes);
    public void Keep(NotifyWishes wishes) => Write("notify.json", wishes, CompanionJson.Default.NotifyWishes);
    public NewsPlace? Place() => Read("news.json", CompanionJson.Default.NewsPlace);
    public void Keep(NewsPlace place) => Write("news.json", place, CompanionJson.Default.NewsPlace);
    /// <summary>What happened while nobody wanted to know is not told afterwards.</summary>
    public void ForgetPlace() => File.Delete(Path.Combine(folder, "news.json"));

    /// <summary>Whether the app asks for the phone's lock when it is opened.</summary>
    public bool Lock
    {
        get => File.Exists(Path.Combine(folder, "lock.json"));
        set
        {
            if (value) File.WriteAllText(Path.Combine(folder, "lock.json"), "true");
            else File.Delete(Path.Combine(folder, "lock.json"));
        }
    }

    /// <summary>⚠️ Not a .json: about the app and not about the EVE Console, so it stays when that is forgotten.</summary>
    private const string UpdatesFile = "updates";
    public UpdateState Updates() => Read(UpdatesFile, MobileJson.Default.UpdateState) ?? new();
    public void Keep(UpdateState updates) => Write(UpdatesFile, updates, MobileJson.Default.UpdateState);

    public OverviewReply? Overview(int hours) => Read(OverviewFile(hours), CompanionJson.Default.OverviewReply);
    public void Keep(OverviewReply overview) => Write(OverviewFile(overview.Hours), overview, CompanionJson.Default.OverviewReply);
    private static string OverviewFile(int hours) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"overview-{hours}.json");

    public MenuReply? Menu() => Read("menu.json", CompanionJson.Default.MenuReply);
    public void Keep(MenuReply menu) => Write("menu.json", menu, CompanionJson.Default.MenuReply);

    /// <summary>What was picked on a screen last: it is still so when the app is opened again.</summary>
    public Dictionary<string, string> Picks(string screen, string? page) => Read(PicksFile(screen, page), CompanionJson.Default.DictionaryStringString) ?? [];
    public void Keep(string screen, string? page, Dictionary<string, string> picks) => Write(PicksFile(screen, page), picks, CompanionJson.Default.DictionaryStringString);
    private static string PicksFile(string screen, string? page) => "picks-" + ScreenFile(screen, null, page);

    /// <summary>So many pages are kept, those last looked at.</summary>
    private const int MostPages = 60;

    public ScreenReply? Screen(string screen, string? show, string? page) => Read(ScreenFile(screen, show, page), CompanionJson.Default.ScreenReply);
    public void Keep(string screen, string? show, string? page, ScreenReply reply)
    {
        // Not as it stood half-way: a list still being made is no use tomorrow.
        if (reply.Sections.Count == 0 && reply.MoreSoon) return;
        Write(ScreenFile(screen, show, page), reply, CompanionJson.Default.ScreenReply);
        if (page is null) return;
        foreach (var old in new DirectoryInfo(folder).GetFiles("page-*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MostPages)) old.Delete();
    }

    /// <summary>⚠️ Its parts come from the PC, and are no file's name as they are.</summary>
    private static string ScreenFile(string screen, string? show, string? page) =>
        (page is null ? "screen-" : "page-") + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{screen}\n{show}\n{page}")))[..32] + ".json";

    /// <summary>Nothing of that EVE Console is left on the phone.</summary>
    public void Forget()
    {
        if (Directory.Exists(Path.Combine(folder, "pictures"))) Directory.Delete(Path.Combine(folder, "pictures"), recursive: true);
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : []) File.Delete(file);
    }

    private T? Read<T>(string name, JsonTypeInfo<T> type) where T : class
    {
        try
        {
            var path = Path.Combine(folder, name);
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), type) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }   // half-written, or of another version: asked for again
    }

    private void Write<T>(string name, T what, JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        // ⚠️ A name of its own: the app and what watches for its notifications write here side by side.
        var half = $"{path}.{Guid.NewGuid():N}";
        File.WriteAllBytes(half, JsonSerializer.SerializeToUtf8Bytes(what, type));
        File.Move(half, path, overwrite: true);
    }
}
