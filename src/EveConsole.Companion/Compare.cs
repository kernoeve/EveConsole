using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace EveConsole.Companion;

/// <summary>A phone without a camera asks to be let in: both screens show a number, and the user says on the PC whether it is the same.</summary>
/// <param name="PublicKey">As in <see cref="PairRequest"/>.</param>
public sealed record CompareStart(string DeviceName, string Platform, string PublicKey);
/// <param name="Promise">What holds the PC to the number it shows next: <see cref="Comparison.Promise"/>.</param>
public sealed record CompareOffer(string Id, string Promise);
public sealed record CompareNumber(string Id, string Number);
public sealed record CompareWait(string Id);

/// <summary>
/// How the number on both screens is made.
///
/// <para>⚠️ In this order, and the order is what makes six digits enough: the PC promises its random number without telling it, the phone
/// tells its own, and only then the PC tells the one it promised. Somebody between the two would have to settle on what to tell each side
/// before knowing what the numbers come to, and has one chance in a million; were either side free to choose last, a computer would find
/// a match in a second.</para>
/// </summary>
public static class Comparison
{
    public static string Random() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Promise(string serverKey, string phoneKey, string serverNumber) =>
        Base64Url.EncodeToString(Hash("promise", serverKey, phoneKey, serverNumber));

    /// <summary>The digits, "042 917".</summary>
    public static string Number(string serverKey, string phoneKey, string phoneNumber, string serverNumber)
    {
        var digits = (BinaryPrimitives.ReadUInt64BigEndian(Hash("number", serverKey, phoneKey, phoneNumber, serverNumber)) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        return $"{digits[..3]} {digits[3..]}";
    }

    private static byte[] Hash(params string[] of) => SHA256.HashData(Encoding.UTF8.GetBytes("eveconsole-companion-compare-1\n" + string.Join('\n', of)));
}

/// <summary>The phone's end of it, from the address typed to the PC's yes.</summary>
public sealed class ComparePairing : IDisposable
{
    /// <summary>How long the PC waits for its user.</summary>
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(3);

    private readonly HttpClient _http;
    private readonly string _address;
    /// <summary>Of whoever answered first, and nobody else from then on.</summary>
    private string? _server;
    private string _id = "";

    private ComparePairing(string address)
    {
        _address = address;
        _http = CompanionClient.Http(shown => (_server ??= shown) == shown, () => [address]);
        _http.Timeout = Life + TimeSpan.FromSeconds(30);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>To be the same on both screens.</summary>
    public string Number { get; private set; } = "";

    /// <summary>What was typed as an address with a port, or null when it is none.</summary>
    public static string? AddressOf(string typed)
    {
        typed = typed.Trim();
        if (PairingLink.ReadAddress(typed) is not null && !IsBareV6(typed)) return typed;
        var with = string.Create(CultureInfo.InvariantCulture, $"{(IsBareV6(typed) ? $"[{typed}]" : typed)}:{CompanionApi.DefaultPort}");
        return PairingLink.ReadAddress(with) is null ? null : with;
        static bool IsBareV6(string text) => text.Count(c => c == ':') > 1 && !text.StartsWith('[');
    }

    /// <summary>Asks, and has the number to show. <see cref="CompanionProblem.BadCode"/> when no PC is waiting for a phone.</summary>
    public static async Task<ComparePairing> StartAsync(string address, IDeviceKey key, string deviceName, string platform, CancellationToken ct = default)
    {
        var made = new ComparePairing(address);
        try
        {
            var mine  = Convert.ToBase64String(key.PublicKey);
            var offer = await CompanionClient.SendAsync(made._http, HttpMethod.Post, CompanionApi.Compare, null, new CompareStart(deviceName, platform, mine),
                CompanionJson.Default.CompareStart, CompanionJson.Default.CompareOffer, ct).ConfigureAwait(false);
            var number = Comparison.Random();
            var told = await CompanionClient.SendAsync(made._http, HttpMethod.Post, CompanionApi.CompareNumber, null, new CompareNumber(offer.Id, number),
                CompanionJson.Default.CompareNumber, CompanionJson.Default.CompareNumber, ct).ConfigureAwait(false);
            if (Comparison.Promise(made._server!, mine, told.Number) != offer.Promise) throw new CompanionException(CompanionProblem.NotTheSame);
            (made._id, made.Number) = (offer.Id, Comparison.Number(made._server!, mine, number, told.Number));
            return made;
        }
        catch { made.Dispose(); throw; }
    }

    /// <summary>Waits for the PC's yes. <see cref="CompanionProblem.BadCode"/> when it was no, or nobody said anything.</summary>
    public async Task<PairedServer> FinishAsync(CancellationToken ct = default)
    {
        var until = Environment.TickCount64 + (long)Life.TotalMilliseconds;
        while (true)
        {
            try
            {
                var reply = await CompanionClient.SendAsync(_http, HttpMethod.Post, CompanionApi.CompareWait, null, new CompareWait(_id),
                    CompanionJson.Default.CompareWait, CompanionJson.Default.PairReply, ct).ConfigureAwait(false);
                return CompanionClient.Paired(_server!, reply, [_address]);
            }
            // The phone was put down to look at the PC, and its connection with it.
            catch (CompanionException ex) when (ex.Problem == CompanionProblem.Unreachable && Environment.TickCount64 < until) { await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false); }
        }
    }
}
