using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace FileSearchAI.Android;

// Сервіс переднього плану на час індексації: зі сповіщенням «Індексація...» система не зупиняє
// застосунок, коли його згорнули або вимкнули екран. Саму роботу робить IndexingService у тому ж
// процесі; сервіс лише тримає процес живим і процесор увімкненим (wake lock).
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public class IndexForegroundService : Service
{
    public const int NotificationId = 1001;
    public const string ActionStop = "com.filesearchai.app.STOP_INDEXING";
    private const string ChannelId = "indexing";
    private PowerManager.WakeLock? _wakeLock;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // Після startForegroundService() система вимагає StartForeground() за кілька секунд,
        // інакше вбиває процес. Тому викликаємо його завжди, навіть якщо це команда «зупинитися»
        // (індексація могла завершитися раніше, ніж сервіс устиг стартувати).
        var text = intent?.GetStringExtra("text") ?? "Індексація...";
        try
        {
            var notification = MakeNotification(this, text);
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(NotificationId, notification, ForegroundService.TypeDataSync);
            else
                StartForeground(NotificationId, notification);
        }
        catch (Exception ex) // напр., система не дозволила сервіс переднього плану
        {
            global::Android.Util.Log.Warn("FileSearchAI", "startForeground: " + ex.Message);
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        if (intent?.Action == ActionStop)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(24))
                StopForeground(StopForegroundFlags.Remove);
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        if (_wakeLock is null && GetSystemService(PowerService) is PowerManager pm)
        {
            _wakeLock = pm.NewWakeLock(WakeLockFlags.Partial, "FileSearchAI:indexing");
            _wakeLock!.Acquire((long)TimeSpan.FromHours(3).TotalMilliseconds); // запобіжник, якщо Stop не прийде
        }
        return StartCommandResult.NotSticky; // після вбивства процесу не перезапускаємо
    }

    public override void OnDestroy()
    {
        if (_wakeLock?.IsHeld == true) _wakeLock.Release();
        _wakeLock = null;
        base.OnDestroy();
    }

    public static Notification MakeNotification(Context ctx, string text)
    {
        var manager = (NotificationManager)ctx.GetSystemService(NotificationService)!;
        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            manager.CreateNotificationChannel(new NotificationChannel(
                ChannelId, "Індексація", NotificationImportance.Low));
            builder = new Notification.Builder(ctx, ChannelId);
        }
        else
        {
#pragma warning disable CA1422 // старий конструктор для Android 7
            builder = new Notification.Builder(ctx);
#pragma warning restore CA1422
        }

        // натискання на сповіщення відкриває застосунок
        var open = ctx.PackageManager!.GetLaunchIntentForPackage(ctx.PackageName!);
        var pending = open is null ? null
            : PendingIntent.GetActivity(ctx, 0, open, PendingIntentFlags.Immutable);

        return builder
            .SetContentTitle("FileSearchAI: індексація")
            .SetContentText(text)
            .SetSmallIcon(Resource.Drawable.Icon)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(pending)
            .Build()!;
    }
}

// Реалізація PlatformHooks.BackgroundWork для Android
public class IndexForegroundWork : IBackgroundWork
{
    private static Context Ctx => global::Android.App.Application.Context;
    private bool _running;

    public void Start(string text) =>
        Send(new Intent(Ctx, typeof(IndexForegroundService)).PutExtra("text", text), running: true);

    public void Update(string text)
    {
        if (!_running) return;
        var manager = (NotificationManager)Ctx.GetSystemService(Context.NotificationService)!;
        manager.Notify(IndexForegroundService.NotificationId, IndexForegroundService.MakeNotification(Ctx, text));
    }

    // не StopService: якщо сервіс ще не встиг викликати StartForeground, система вб'є процес
    public void Stop()
    {
        if (!_running) return;
        Send(new Intent(Ctx, typeof(IndexForegroundService))
            .SetAction(IndexForegroundService.ActionStop)
            .PutExtra("text", "Готово"), running: false);
    }

    private void Send(Intent intent, bool running)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) Ctx.StartForegroundService(intent);
        else Ctx.StartService(intent);
        _running = running;
    }
}
