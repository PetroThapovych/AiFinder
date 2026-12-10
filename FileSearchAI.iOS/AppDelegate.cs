using Avalonia;
using Avalonia.iOS;
using Foundation;

namespace FileSearchAI.iOS;

// Точка входу iOS: Avalonia створює вікно й показує MainView (див. App.axaml.cs, ISingleViewApplicationLifetime)
[Register("AppDelegate")]
public partial class AppDelegate : AvaloniaAppDelegate<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        // моделі лежать у пакеті застосунку (BundleResource), доступні лише для читання — цього досить
        AppPaths.ModelDirectory = Path.Combine(NSBundle.MainBundle.ResourcePath!, "Models");

        // iOS не дає застосункам доступу до всієї пам'яті: лише папки, вибрані користувачем у «Файлах»
        PlatformHooks.SupportsDeviceIndexing = false;
        PlatformHooks.DeviceRoots = () => Array.Empty<string>();
        PlatformHooks.HasDeviceAccess = () => false;
        PlatformHooks.RequestDeviceAccess = () => Task.FromResult(false);

        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
