using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Security.Keystore;
using EveConsole.Companion;
using EveConsole.Mobile;
using Java.Security;
using Java.Security.Spec;

namespace EveConsole.Android;

/// <summary>What Android does for the phone app.</summary>
internal sealed class AndroidPhone(Context context) : IPhone
{
    public IDeviceKey Key { get; } = new KeyStoreKey();

    /// <summary>What its owner named it, or its model.</summary>
    public string Name => (Settings.Global.GetString(context.ContentResolver, "device_name") is { Length: > 0 } given ? given : Build.Model) ?? "Android";

    public string Platform => $"Android {Build.VERSION.Release}";
    public string DataFolder => Path.Combine(context.FilesDir!.AbsolutePath, "eveconsole");

    public event Action? Moved
    {
        add    { Networks.Listen(context); Networks.Moved += value; }
        remove => Networks.Moved -= value;
    }

    public Task<string?> ScanAsync(string prompt) => MainActivity.Current?.ScanAsync(prompt) ?? Task.FromResult<string?>(null);

    public bool OpenPage(Uri address)
    {
        using var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(address.AbsoluteUri));
        intent.AddFlags(ActivityFlags.NewTask);
        try { context.StartActivity(intent); return true; }
        catch (ActivityNotFoundException) { return false; }
    }

    public bool CanLock => ((KeyguardManager)context.GetSystemService(Context.KeyguardService)!).IsDeviceSecure;
    public async Task<bool> UnlockAsync(string title) => MainActivity.Current is { } window && await window.UnlockAsync(title);

    public bool CanNotify => Notifications.Allowed(context);
    public async Task<bool> AllowNotifyAsync() => MainActivity.Current is { } window && await window.AllowNotifyAsync();
    public void Watch(bool on) => WatchService.Set(context, on);
    public bool ShowsWatching => Notifications.ShowsConnection(context);
    public void OpenWatching() => Notifications.OpenConnection(context);
    public void Notify(NewsItem news) => Notifications.Show(context, news);
    public void TakeBack(string newsId) => Notifications.Clear(context, newsId);
}

/// <summary>
/// A key made in Android's key store, and by the phone's secure hardware where it has any. It signs in there; nothing, this
/// app included, can read it out, so a copy of the app's files lets nobody in.
/// </summary>
internal sealed class KeyStoreKey : IDeviceKey
{
    private const string Store = "AndroidKeyStore";
    private const string Name  = "eveconsole-device";

    /// <summary>⚠️ Not before it is needed: the app opens with what it last had, and need not wait for this.</summary>
    private (IPrivateKey Private, byte[] Public) Key()
    {
        // Of all of them in this app: two that found no key at one moment would each make one, and the later replaces the earlier.
        lock (Gate) return _key ??= Open();
    }
    private (IPrivateKey, byte[])? _key;
    private static readonly Lock Gate = new();

    private static (IPrivateKey, byte[]) Open()
    {
        var store = KeyStore.GetInstance(Store)!;
        store.Load(null);
        if (!store.ContainsAlias(Name))
        {
            var make = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmEc, Store)!;
            using var how = new KeyGenParameterSpec.Builder(Name, KeyStorePurpose.Sign);
            how.SetAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"));
            how.SetDigests(KeyProperties.DigestSha256);
            make.Initialize(how.Build());
            make.GenerateKeyPair();
        }
        return (Java.Interop.JavaObjectExtensions.JavaCast<IPrivateKey>(store.GetKey(Name, null)!)!, store.GetCertificate(Name)!.PublicKey!.GetEncoded()!);
    }

    public byte[] PublicKey => Try(() => Key().Public);

    /// <summary>⚠️ The store fails now and then, as just after the phone started. Said like any other trouble, and tried again the next time.</summary>
    private static T Try<T>(Func<T> what)
    {
        try { return what(); }
        catch (Exception ex) { throw new CompanionException(CompanionProblem.Failed, ex.Message, ex); }
    }

    public byte[] Sign(byte[] data) => Try(() =>
    {
        using var signature = Signature.GetInstance("SHA256withECDSA")!;
        signature.InitSign(Key().Private);
        signature.Update(data);
        return signature.Sign()!;
    });
}
