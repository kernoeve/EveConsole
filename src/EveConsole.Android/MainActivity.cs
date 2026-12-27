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
    }

    protected override void OnDestroy()
    {
        if (Current == this) Current = null;
        _scan?.TrySetResult(null);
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
        if (requestCode == ScanRequest) _scan?.TrySetResult(resultCode == Result.Ok ? data?.GetStringExtra("SCAN_RESULT") : null);
    }
}
