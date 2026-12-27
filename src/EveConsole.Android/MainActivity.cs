using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using EveConsole.Mobile;

namespace EveConsole.Android;

[Application]
public sealed class AndroidApp(IntPtr handle, JniHandleOwnership transfer) : AvaloniaAndroidApplication<PhoneApp>(handle, transfer)
{
    public override void OnCreate()
    {
        PhoneApp.Phone = new AndroidPhone(this);
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont();
}

/// <summary>The app's one window. It opens the links the PC's Settings page makes, too.</summary>
[Activity(Label = "EVE Console", Theme = "@style/PhoneTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.UiMode | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.FontScale)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "eveconsole", DataHost = "pair")]
public sealed class MainActivity : AvaloniaMainActivity
{
    private const int ScanRequest = 0x5CA;

    public static MainActivity? Current { get; private set; }

    private TaskCompletionSource<string?>? _scan;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
        // ⚠️ Not when it is only made anew, turned on its side say: it would go back to where the notification led.
        if (savedInstanceState is null) GoTo(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent!);
        GoTo(intent);
    }

    /// <summary>To what a notification that was tapped is about.</summary>
    private static void GoTo(Intent? intent)
    {
        if (intent?.GetStringExtra(Notifications.Opens) is { Length: > 0 } opens) (Avalonia.Application.Current as PhoneApp)?.Model?.GoFromOutside(opens);
    }

    // ── The phone's lock ──

    private const int UnlockRequest = 0x5CC;
    private TaskCompletionSource<bool>? _unlock;

    public Task<bool> UnlockAsync(string title)
    {
        _unlock?.TrySetResult(false);
        var answer = _unlock = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            new global::Android.Hardware.Biometrics.BiometricPrompt.Builder(this).SetTitle(title)
                .SetAllowedAuthenticators((int)(global::Android.Hardware.Biometrics.BiometricManagerAuthenticators.BiometricWeak | global::Android.Hardware.Biometrics.BiometricManagerAuthenticators.DeviceCredential))
                .Build().Authenticate(new CancellationSignal(), MainExecutor!, new Unlocked(answer));
        }
        // Before Android 11, its own page for the PIN, which takes a finger too where the phone has one set up.
#pragma warning disable CA1422
        else if (((KeyguardManager)GetSystemService(KeyguardService)!).CreateConfirmDeviceCredentialIntent(title, (string?)null) is { } ask) StartActivityForResult(ask, UnlockRequest);
#pragma warning restore CA1422
        else answer.TrySetResult(false);
        return answer.Task;
    }

    private sealed class Unlocked(TaskCompletionSource<bool> answer) : global::Android.Hardware.Biometrics.BiometricPrompt.AuthenticationCallback
    {
        public override void OnAuthenticationSucceeded(global::Android.Hardware.Biometrics.BiometricPrompt.AuthenticationResult? result) => answer.TrySetResult(true);
        // A finger that is not known is asked for again by the phone itself; this is the end of asking.
        public override void OnAuthenticationError(global::Android.Hardware.Biometrics.BiometricErrorCode errorCode, Java.Lang.ICharSequence? errString) => answer.TrySetResult(false);
    }

    protected override void OnPause()
    {
        // A locked app does not show itself in the list of recent ones either.
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) SetRecentsScreenshotEnabled((Avalonia.Application.Current as PhoneApp)?.Model?.Store.Lock != true);
        base.OnPause();
    }

    private const int NotifyRequest = 0x5CB;
    private TaskCompletionSource<bool>? _allow;

    public Task<bool> AllowNotifyAsync()
    {
        // Before Android 13 an app may, unless its owner turned that off in the settings, where only they turn it on again.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return Task.FromResult(Notifications.Allowed(this));
        _allow?.TrySetResult(false);
        _allow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestPermissions([global::Android.Manifest.Permission.PostNotifications], NotifyRequest);
        return _allow.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == NotifyRequest) _allow?.TrySetResult(Notifications.Allowed(this));
    }

    protected override void OnDestroy()
    {
        if (Current == this) Current = null;
        _scan?.TrySetResult(null);
        _allow?.TrySetResult(false);
        _unlock?.TrySetResult(false);
        base.OnDestroy();
    }

    /// <summary>Opens the camera page of the library named in the project file, by name: it has no class here.</summary>
    public Task<string?> ScanAsync(string prompt)
    {
        _scan?.TrySetResult(null);
        _scan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var intent = new Intent("com.google.zxing.client.android.SCAN");
        intent.SetClassName(this, "com.journeyapps.barcodescanner.CaptureActivity");
        intent.PutExtra("SCAN_FORMATS", "QR_CODE");
        intent.PutExtra("PROMPT_MESSAGE", prompt);
        intent.PutExtra("BEEP_ENABLED", false);
        intent.PutExtra("SCAN_ORIENTATION_LOCKED", false);
        StartActivityForResult(intent, ScanRequest);
        return _scan.Task;
    }

    protected override void OnActivityResult(int requestCode, [GeneratedEnum] Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data!);
        if (requestCode == UnlockRequest) _unlock?.TrySetResult(resultCode == Result.Ok);
        if (requestCode == ScanRequest) _scan?.TrySetResult(resultCode == Result.Ok ? data?.GetStringExtra("SCAN_RESULT") : null);
    }
}
