using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>
/// The key that phones know this EVE Console by. A phone is given its fingerprint by the code on the screen, and from then on
/// talks to nobody who cannot prove they hold it.
///
/// <para>⚠️ The database's, not this PC's, kept with the saved logins: any PC of the same database may be the one that
/// answers, and the one that does may change. Losing it, or another being made, means every phone has to be let in again.</para>
/// </summary>
public sealed class CompanionIdentity : IDisposable
{
    private const string Reference = "companion-key";
    private const string Renewal   = """{"Kind":"companion-key-renewed"}""";

    private readonly ClientSignals _signals;
    /// <summary>There is another key now, made here or by another process on this database. On whichever thread heard of it.</summary>
    public event Action? Renewed;

    public CompanionIdentity(ClientSignals signals) => (_signals = signals).Received += Signalled;

    private void Signalled(string payload)
    {
        if (payload != Renewal) return;
        _key = null;
        Renewed?.Invoke();
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile byte[]? _key;

    public void Dispose()
    {
        _signals.Received -= Signalled;
        _gate.Dispose();
    }

    /// <summary>The public key phones know this EVE Console by, made the first time it is asked for.</summary>
    public async Task<byte[]> PublicKeyAsync(CancellationToken ct = default)
    {
        using var key = await KeyAsync(ct).ConfigureAwait(false);
        return key.ExportSubjectPublicKeyInfo();
    }

    /// <summary>
    /// A certificate around the key, because that is what a TLS server shows. What it says is of no interest to a phone,
    /// which looks only at the key, so one is made whenever the server starts.
    /// </summary>
    public async Task<X509Certificate2> CertificateAsync(CancellationToken ct = default)
    {
        using var key = await KeyAsync(ct).ConfigureAwait(false);
        var now = AppClock.UtcNow;
        using var certificate = new CertificateRequest("CN=EVE Console", key, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddYears(-1), now.AddYears(20));
        // ⚠️ Out and in again: Windows does not serve TLS with a key that is only in memory.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>Something only an EVE Console with this key can work out, and the same every time: for <paramref name="purpose"/> and nothing else.</summary>
    public async Task<byte[]> SecretAsync(string purpose, CancellationToken ct = default)
    {
        using var key = await KeyAsync(ct).ConfigureAwait(false);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, key.ExportParameters(includePrivateParameters: true).D!, 32, info: System.Text.Encoding.UTF8.GetBytes("eveconsole-" + purpose));
    }

    /// <summary>Shows that this EVE Console has the key. ECDSA with SHA-256, the two halves one after the other.</summary>
    public async Task<byte[]> SignAsync(byte[] what, CancellationToken ct = default)
    {
        using var key = await KeyAsync(ct).ConfigureAwait(false);
        return key.SignData(what, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <summary>Another key in place of the one there is, which no phone knows. For one that cannot be opened any more.</summary>
    public async Task RenewAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _key = null;
            await Task.Run(() => AppConfig.SetServicePassword(Reference, null), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        await _signals.PublishAsync(Renewal, ct).ConfigureAwait(false);
    }

    private async Task<ECDsa> KeyAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Off this thread: the database is asked, or the keyring, and neither can be awaited.
            var saved = _key ?? await Task.Run(Saved, ct).ConfigureAwait(false);
            _key = saved;
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(saved, out _);
            return key;
        }
        finally { _gate.Release(); }
    }

    private static byte[] Saved()
    {
        if (AppConfig.GetServicePassword(Reference) is { } saved) return Convert.FromBase64String(saved);
        // ⚠️ One that is there and does not open, as with a locked keyring or another database password, is not replaced unasked.
        if (AppConfig.HasServicePassword(Reference)) throw new InvalidOperationException(CommonText.CompanionKeyLocked);

        using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return AppConfig.KeepServicePassword(Reference, Convert.ToBase64String(made.ExportPkcs8PrivateKey())) is { } kept
            ? Convert.FromBase64String(kept) : throw new InvalidOperationException(CommonText.CompanionKeyLocked);
    }
}
