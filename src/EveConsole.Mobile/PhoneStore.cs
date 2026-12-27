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

    public OverviewReply? Overview(int hours) => Read(OverviewFile(hours), CompanionJson.Default.OverviewReply);
    public void Keep(OverviewReply overview) => Write(OverviewFile(overview.Hours), overview, CompanionJson.Default.OverviewReply);
    private static string OverviewFile(int hours) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"overview-{hours}.json");

    /// <summary>Nothing of that EVE Console is left on the phone.</summary>
    public void Forget()
    {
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
        File.WriteAllBytes(path + ".new", JsonSerializer.SerializeToUtf8Bytes(what, type));
        File.Move(path + ".new", path, overwrite: true);
    }
}
