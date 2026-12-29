using System.Globalization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.OS;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Mobile;

namespace EveConsole.Android;

/// <summary>The app's notifications as Android shows them. Its owner sets how loud each kind is in Android's own settings.</summary>
internal static class Notifications
{
    public const string Opens = "opens", News = "news";
    /// <summary>The one Android asks for while the connection is kept. ⚠️ Never 0, which it refuses.</summary>
    public const int Watching = 1;
    private const int Told = 2;
    private const string WatchChannel = "connection";

    private static NotificationManager Of(Context context) => (NotificationManager)context.GetSystemService(Context.NotificationService)!;

    public static bool Allowed(Context context) => Of(context).AreNotificationsEnabled();

    /// <summary>Named again each time: the language may be another by now.</summary>
    private static NotificationManager WithChannels(Context context)
    {
        var all = Of(context);
        all.CreateNotificationChannel(new NotificationChannel(NewsKinds.Alarm, MobileText.NotifyAlarms, NotificationImportance.High));
        // Heard, but not laid over what is on the screen: none of these is a matter of minutes.
        all.CreateNotificationChannel(new NotificationChannel(NewsKinds.Alert, MobileText.Alerts, NotificationImportance.Default));
        all.CreateNotificationChannel(new NotificationChannel(NewsKinds.Message, MobileText.NotifyMessages, NotificationImportance.High));
        all.CreateNotificationChannel(new NotificationChannel(WatchChannel, MobileText.Connection, NotificationImportance.Min));
        return all;
    }

    // ⚠️ Android wants one for as long as the connection is kept, and makes it louder than the least again where the app asks
    // for that. Only the phone's owner can hide it, and then the connection is kept all the same.
    public static bool ShowsConnection(Context context) => Allowed(context) && Of(context).GetNotificationChannel(WatchChannel)?.Importance != NotificationImportance.None;

    public static void OpenConnection(Context context)
    {
        WithChannels(context);
        using var intent = new Intent(global::Android.Provider.Settings.ActionChannelNotificationSettings);
        intent.PutExtra(global::Android.Provider.Settings.ExtraAppPackage, context.PackageName);
        intent.PutExtra(global::Android.Provider.Settings.ExtraChannelId, WatchChannel);
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
    }

    public static Notification Connected(Context context, string pc)
    {
        WithChannels(context);
        return new Notification.Builder(context, WatchChannel)
            .SetSmallIcon(Resource.Drawable.notify)!
            .SetContentTitle(string.Format(CultureInfo.CurrentCulture, MobileText.NotifyWatching, pc))!
            .SetContentIntent(Open(context, ""))!
            .SetOngoing(true)!
            .SetShowWhen(false)!
            .Build()!;
    }

    public static void Show(Context context, NewsItem news)
    {
        var made = new Notification.Builder(context, news.Kind is NewsKinds.Message or NewsKinds.Alert ? news.Kind : NewsKinds.Alarm)
            .SetSmallIcon(Resource.Drawable.notify)!
            .SetContentTitle(news.Title)!
            .SetContentText(news.Text)!
            .SetStyle(new Notification.BigTextStyle().BigText(news.Text))!
            .SetWhen(news.At.ToUnixTimeMilliseconds())!
            .SetShowWhen(true)!
            .SetCategory(news.Kind switch { NewsKinds.Message => Notification.CategoryMessage, NewsKinds.Alert => Notification.CategoryStatus, _ => Notification.CategoryAlarm })!
            .SetContentIntent(Open(context, news.Opens ?? ""))!
            .SetAutoCancel(true)!;
        if (news.Answer is { } answer)
        {
            // ⚠️ Its own action for each: two that differ only in what they carry are one and the same to Android.
            var intent = new Intent(context, typeof(AnswerReceiver)).SetAction("answer:" + news.Id)!.PutExtra(News, news.Id)!;
            made.AddAction(new Notification.Action.Builder(null, answer, PendingIntent.GetBroadcast(context, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)).Build());
        }
        WithChannels(context).Notify(news.Id, Told, made.Build());
    }

    public static void Clear(Context context, string id) => Of(context).Cancel(id, Told);

    private static PendingIntent Open(Context context, string opens)
    {
        var intent = new Intent(context, typeof(MainActivity)).SetAction("open:" + opens)!.PutExtra(Opens, opens)!.AddFlags(ActivityFlags.SingleTop)!;
        return PendingIntent.GetActivity(context, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }
}

/// <summary>Says so when the phone goes over to another network. ⚠️ On a thread of Android's own.</summary>
internal sealed class Networks(Action moved) : ConnectivityManager.NetworkCallback
{
    private bool _hasBegun;

    // ── For the app itself ──

    private static Networks? _app;
    public static event Action? Moved;

    /// <summary>From now on, for as long as the process lives. ⚠️ Not with the activity, which comes and goes.</summary>
    public static void Listen(Context context)
    {
        if (_app is not null) return;
        _app = new(() => Moved?.Invoke());
        ((ConnectivityManager)context.ApplicationContext!.GetSystemService(Context.ConnectivityService)!).RegisterDefaultNetworkCallback(_app);
    }

    public override void OnAvailable(Network network)
    {
        // The first is the one it began on.
        if (_hasBegun) moved();
        _hasBegun = true;
    }
}

/// <summary>Keeps the connection to the PC while the app is closed. ⚠️ In the foreground, as Android calls it, with a quiet notification
/// of its own: anything else is stopped within minutes, and has no network while the phone sleeps.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class WatchService : Service
{
    private CancellationTokenSource? _stop;
    private NewsWatch? _watch;
    private Networks? _networks;
    private int _latest;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var phone = new AndroidPhone(this);
        var store = new PhoneStore(phone.DataFolder);
        var note  = Notifications.Connected(this, store.Server()?.Info.Name ?? "");
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(Notifications.Watching, note, ForegroundService.TypeConnectedDevice);
        else StartForeground(Notifications.Watching, note);

        _latest = startId;
        LookLater();
        if (intent?.Action == LookAgain && _watch is { } going) { going.Look(); return StartCommandResult.Sticky; }

        // Asked for again: something else is wanted, or it is another PC.
        End();
        var stop  = _stop  = new();
        var watch = _watch = new(phone, store);
        _ = Task.Run(async () =>
        {
            using (watch)
                while (!stop.IsCancellationRequested)
                {
                    try { await watch.RunAsync(stop.Token); break; }
                    // A full phone, or a key store not up yet after a start. ⚠️ Not the end of it: the service would stand there and watch nothing.
                    catch (Exception) when (!stop.IsCancellationRequested) { await Task.Delay(TimeSpan.FromMinutes(1)); }
                    catch (Exception) { /* NOSONAR - stopped, in the middle of something */ }
                }
            // ⚠️ On the thread the starts come in on, and with the latest of them: Android ignores an earlier one.
            new Handler(Looper.MainLooper!).Post(() =>
            {
                if (_watch != watch) return;
                End();
                StopSelf(_latest);
            });
        });
        _networks = new(watch.Again);
        Connectivity.RegisterDefaultNetworkCallback(_networks);
        return StartCommandResult.Sticky;
    }

    private const string LookAgain = "look";
    private AlarmManager Clock => (AlarmManager)GetSystemService(AlarmService)!;
    private PendingIntent Look => PendingIntent.GetForegroundService(this, 0, new Intent(this, typeof(WatchService)).SetAction(LookAgain), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    /// <summary>In ten minutes or so, asleep or not: Android allows one that wakes a sleeping phone every nine.</summary>
    private void LookLater() => Clock.SetAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, SystemClock.ElapsedRealtime() + (long)TimeSpan.FromMinutes(10).TotalMilliseconds, Look);

    private ConnectivityManager Connectivity => (ConnectivityManager)GetSystemService(ConnectivityService)!;

    private void End()
    {
        if (_networks is not null) Connectivity.UnregisterNetworkCallback(_networks);
        _networks = null;
        _stop?.Cancel();
        (_stop, _watch) = (null, null);
    }

    public override void OnDestroy()
    {
        End();
        Clock.Cancel(Look);
        base.OnDestroy();
    }

    public static void Set(Context context, bool on)
    {
        var intent = new Intent(context, typeof(WatchService));
        if (!on) { context.StopService(intent); return; }
        try { context.StartForegroundService(intent); }
        // Behind the scenes Android does not let an app start one. It starts it by itself then, or the app does the next time it is opened.
        catch (Java.Lang.IllegalStateException) { /* NOSONAR */ }
    }
}

/// <summary>The phone was started anew, or the app updated: the connection is kept again.</summary>
[BroadcastReceiver(Exported = true)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced])]
public sealed class StartReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent?.Action is not (Intent.ActionBootCompleted or Intent.ActionMyPackageReplaced)) return;
        var store = new PhoneStore(new AndroidPhone(context).DataFolder);
        if (store.Server() is not null && store.Wishes() is { Any: true }) WatchService.Set(context, true);
    }
}

/// <summary>The button on an alarm's notification: seen to, here and on every PC.</summary>
[BroadcastReceiver(Exported = false)]
public sealed class AnswerReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent?.GetStringExtra(Notifications.News) is not { } id) return;
        var phone = new AndroidPhone(context);
        if (new PhoneStore(phone.DataFolder).Server() is not { } server) return;
        var pending = GoAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = new CompanionClient(server, phone.Key);
                // ⚠️ Android gives this ten seconds, and stops the app when it takes longer.
                using var within = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await client.AnswerNewsAsync(id, within.Token);
                Notifications.Clear(context, id);
            }
            catch (CompanionException ex) when (ex.Problem == CompanionProblem.Gone) { Notifications.Clear(context, id); }   // over already
            catch (Exception ex) when (ex is CompanionException or System.OperationCanceledException) { /* NOSONAR - it stays, to be pressed again */ }
            finally { pending?.Finish(); }
        });
    }
}
