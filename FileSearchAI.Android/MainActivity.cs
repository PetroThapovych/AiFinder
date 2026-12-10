using Android.App;
using Android.Content.PM;
using Avalonia.Android;

namespace FileSearchAI.Android;

[Activity(
    Label = "FileSearchAI",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    // поточне вікно: потрібне, щоб відкрити налаштування дозволу (DeviceAccess)
    public static MainActivity? Current { get; private set; }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }

    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        Current = this;
        // кнопка/жест «Назад» на головному екрані: згортаємо застосунок, як звичайні Android-програми
        AppPaths.ExitApp = () => MoveTaskToBack(true);
        base.OnCreate(savedInstanceState);
    }
}
