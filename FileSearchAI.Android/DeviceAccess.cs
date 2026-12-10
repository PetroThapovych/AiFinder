using Android;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using AEnvironment = Android.OS.Environment;
using AUri = Android.Net.Uri;

namespace FileSearchAI.Android;

// Доступ до всієї спільної пам'яті для кнопки «Індексувати весь пристрій».
// Android 11+: дозвіл «Доступ до всіх файлів» (MANAGE_EXTERNAL_STORAGE), вмикається в налаштуваннях.
// Android 7–10: звичайний дозвіл READ_EXTERNAL_STORAGE.
public static class DeviceAccess
{
    public static void Register()
    {
        PlatformHooks.DeviceRoots = () =>
            new[] { AEnvironment.ExternalStorageDirectory!.AbsolutePath };
        PlatformHooks.HasDeviceAccess = HasAccess;
        PlatformHooks.RequestDeviceAccess = RequestAsync;
        PlatformHooks.ContentToLocalPath = ContentToLocal;
        PlatformHooks.BackgroundWork = new IndexForegroundWork();
    }

    private static bool HasAccess()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            return AEnvironment.IsExternalStorageManager;
        var ctx = global::Android.App.Application.Context;
        return ctx.CheckSelfPermission(Manifest.Permission.ReadExternalStorage) == Permission.Granted;
    }

    private static async Task<bool> RequestAsync()
    {
        var activity = MainActivity.Current;
        if (activity is null) return HasAccess();

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var pkg = AUri.Parse("package:" + activity.PackageName);
            try
            {
                activity.StartActivity(new Intent(Settings.ActionManageAppAllFilesAccessPermission, pkg));
            }
            catch (ActivityNotFoundException) // деякі оболонки не мають сторінки для одного застосунку
            {
                activity.StartActivity(new Intent(Settings.ActionManageAllFilesAccessPermission));
            }
        }
        else
        {
            activity.RequestPermissions(new[] { Manifest.Permission.ReadExternalStorage }, 1);
        }

        // чекаємо, поки користувач увімкне дозвіл і повернеться (до 2 хвилин)
        for (int i = 0; i < 240; i++)
        {
            if (HasAccess())
            {
                RequestNotifications(activity);
                return true;
            }
            await Task.Delay(500);
        }
        return false;
    }

    // Android 13+: без цього дозволу сповіщення про індексацію не видно (сама індексація працює)
    private static void RequestNotifications(global::Android.App.Activity activity)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33)
            && activity.CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            activity.RequestPermissions(new[] { Manifest.Permission.PostNotifications }, 2);
    }

    // content://com.android.externalstorage.documents/tree/.../document/primary%3ADocuments%2Fa.txt
    //   -> /storage/emulated/0/Documents/a.txt (лише внутрішня пам'ять, "primary:")
    private static string? ContentToLocal(string path)
    {
        if (!path.StartsWith("content://com.android.externalstorage.documents/")) return null;
        var segment = path[(path.LastIndexOf('/') + 1)..];
        var doc = System.Uri.UnescapeDataString(segment);
        if (!doc.StartsWith("primary:")) return null;
        var root = AEnvironment.ExternalStorageDirectory!.AbsolutePath;
        var rest = doc["primary:".Length..].Trim('/');
        return rest.Length == 0 ? root : root + "/" + rest;
    }
}
