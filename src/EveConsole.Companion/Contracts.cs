using System.Text.Json;
using System.Text.Json.Serialization;

namespace EveConsole.Companion;

/// <summary>The addresses a phone asks. ⚠️ Phones are updated when their owners like: what is here stays, and what it answers only grows.</summary>
public static class CompanionApi
{
    /// <summary>How a phone knows it has an EVE Console, before it says who it is.</summary>
    public const string Hello = "/v1/hello";
    public const string Pair  = "/v1/pair";
    /// <summary>Without a camera, in this order: asking, the phone's random number for the PC's, and the wait for a yes.</summary>
    public const string Compare       = "/v1/pair/compare";
    public const string CompareNumber = "/v1/pair/compare/number";
    public const string CompareWait   = "/v1/pair/compare/wait";
    /// <summary>A number to sign, and then the signature for a session.</summary>
    public const string Challenge = "/v1/session/challenge";
    public const string Session   = "/v1/session";
    /// <summary>GET: its own entry in the list. DELETE: off the list.</summary>
    public const string Device    = "/v1/device";
    public const string Overview  = "/v1/overview";
    public const string DismissAlert = "/v1/alerts/dismiss";
    /// <summary>GET: which screens there are. With an id after it, GET: that screen; POST: something done on it.</summary>
    public const string Screens   = "/v1/screens";
    /// <summary>GET, after a screen: one of its pictures, "of" which; made small unless "whole".</summary>
    public const string Image     = "image";

    /// <summary>GET: what happened since, waited for. POST: an answer to some of it.</summary>
    public const string News      = "/v1/news";
    /// <summary>The longest a question for news is left open.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(4);

    public const int DefaultPort = 21568;

    /// <summary>What a phone signs to open a session: the number it was given, tied to this use of it, this phone and this EVE Console,
    /// so that nobody who is handed one signature has any use for it elsewhere.</summary>
    public static byte[] ToSign(string serverKey, string deviceId, string challenge) =>
        System.Text.Encoding.UTF8.GetBytes(string.Join('\n', "eveconsole-companion-session-1", serverKey, deviceId, challenge));
}

public sealed record HelloReply(string App, int Version);

/// <param name="Secret">The one in the code on the PC's screen.</param>
/// <param name="PublicKey">The phone's own, whose private half never leaves it: SubjectPublicKeyInfo in base 64, ECDSA on P-256.</param>
public sealed record PairRequest(string Secret, string DeviceName, string Platform, string PublicKey);
public sealed record PairReply(string DeviceId, ServerInfo Server);

public sealed record ChallengeRequest(string DeviceId);
public sealed record ChallengeReply(string Challenge);
/// <param name="Signature">Over <see cref="CompanionApi.ToSign"/>, SHA-256, DER, in base 64.</param>
public sealed record SessionRequest(string DeviceId, string Challenge, string Signature);
public sealed record SessionReply(string Token, ServerInfo Server);

/// <summary>What a phone keeps up to date about the EVE Console it belongs to.</summary>
/// <param name="Addresses">Where it is reached now, best first. They change when the PC moves to another network.</param>
/// <param name="Language">Its interface language, which the texts it sends are in.</param>
/// <param name="Away">How this phone reaches it from anywhere else, or null when its owner has not turned that on.</param>
public sealed record ServerInfo(string Name, IReadOnlyList<string> Addresses, string Language, string Version, AwayWay? Away = null);

/// <summary>Why something was refused. <see cref="Error"/> is one of <see cref="CompanionErrors"/>.</summary>
public sealed record ErrorReply(string Error);

public static class CompanionErrors
{
    /// <summary>The code on the PC's screen is not one of its codes, was used, or is too old.</summary>
    public const string BadCode = "bad-code";
    /// <summary>This phone is not on the list, or no longer.</summary>
    public const string UnknownDevice = "unknown-device";
    /// <summary>No session, or one that has ended. Another is opened.</summary>
    public const string NoSession = "no-session";
    public const string TooMany = "too-many";
    public const string BadRequest = "bad-request";
    /// <summary>What was asked for, or was to be done something to, is not there any more.</summary>
    public const string Gone = "gone";
    public const string Failed = "failed";
}

// ── Overview ─────────────────────────────────────────────────────────────────

/// <param name="Hours">How far back the activity goes.</param>
/// <param name="HasCharacters">False on an EVE Console nobody has signed a character in to yet.</param>
public sealed record OverviewReply(DateTimeOffset At, int Hours, bool HasCharacters, IReadOnlyList<AlertItem> Alerts, ActivityFigures Activity);

/// <param name="Place">The tool it leads to, by name; "" for none. A phone that does not know one shows the alert all the same.</param>
/// <param name="CharacterId">Whose it is, or 0.</param>
/// <param name="DismissKey">Sent back to be rid of it, or null when only seeing to it is.</param>
/// <param name="Opens">The phone's own screen about it, or null when it has none.</param>
public sealed record AlertItem(string Message, string Place, long CharacterId, string CharacterName, string? DismissKey, string? Opens = null);

public sealed record ActivityFigures(
    decimal Sold, int Sales, decimal Bought, int Purchases, int SellOrders, decimal SellOrdersIsk, int BuyOrders, decimal BuyOrdersIsk,
    int Contracts, int JobsRunning, int JobsDelivered, int Kills, int Losses);

public sealed record DismissRequest(string Key);

/// <summary>⚠️ Made at build time: a phone app is trimmed, and reflection would find its records gone.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HelloReply))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairReply))]
[JsonSerializable(typeof(CompareStart))]
[JsonSerializable(typeof(CompareOffer))]
[JsonSerializable(typeof(CompareNumber))]
[JsonSerializable(typeof(CompareWait))]
[JsonSerializable(typeof(ChallengeRequest))]
[JsonSerializable(typeof(ChallengeReply))]
[JsonSerializable(typeof(SessionRequest))]
[JsonSerializable(typeof(SessionReply))]
[JsonSerializable(typeof(ServerInfo))]
[JsonSerializable(typeof(ErrorReply))]
[JsonSerializable(typeof(OverviewReply))]
[JsonSerializable(typeof(DismissRequest))]
[JsonSerializable(typeof(PairedServer))]
[JsonSerializable(typeof(MenuReply))]
[JsonSerializable(typeof(ScreenReply))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(ActRequest))]
[JsonSerializable(typeof(ActReply))]
[JsonSerializable(typeof(NewsReply))]
[JsonSerializable(typeof(NewsAnswer))]
[JsonSerializable(typeof(NotifyWishes))]
[JsonSerializable(typeof(NewsPlace))]
public sealed partial class CompanionJson : JsonSerializerContext;
