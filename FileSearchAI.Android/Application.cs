using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace FileSearchAI.Android;

[global::Android.App.Application]
public class Application : AvaloniaAndroidApplication<App>
{
    protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    public override void OnCreate()
    {
        // Моделі лежать в APK (assets), а ONNX Runtime і SQLite потребують звичайних файлів.
        // При першому запуску копіюємо їх у внутрішнє сховище застосунку.
        var dir = Path.Combine(FilesDir!.AbsolutePath, "models");
        AppPaths.ModelDirectory = dir;
        AppPaths.PrepareModels = () => CopyModelsFromAssets(dir);
        DeviceAccess.Register();
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();

    private void CopyModelsFromAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var name in AppPaths.ModelFiles)
        {
            var target = Path.Combine(dir, name);
            if (File.Exists(target)) continue; // уже скопійовано

            // спершу в тимчасовий файл, потім перейменування: обірване копіювання не лишить битий файл
            var tmp = target + ".tmp";
            using (var src = Assets!.Open(name))
            using (var dst = File.Create(tmp))
                src.CopyTo(dst, 1 << 20);
            File.Move(tmp, target, overwrite: true);
        }
    }
}
