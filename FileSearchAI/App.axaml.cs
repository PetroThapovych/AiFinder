using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FileSearchAI.Views;
using Microsoft.Extensions.DependencyInjection;
using SQLite;

namespace FileSearchAI;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    // Реєстрація сервісів у DI (те, що в MAUI-версії робив MauiProgram)
    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton(_ =>
            new SQLiteAsyncConnection(Path.Combine(AppPaths.AppDataDirectory, "index.db")));

        // моделі вантажаться при першому використанні (див. LazyModels.cs)
        services.AddSingleton<IEmbeddingService>(_ => new LazyEmbeddingService(() => new OnnxEmbeddingService(
            AppPaths.Model("e5_q.onnx"), AppPaths.Model("sentencepiece.bpe.model"))));

        services.AddSingleton<IFileAccess, FileAccessService>();
        services.AddSingleton<IClipService>(_ => new LazyClipService(() => new ClipService()));
        services.AddSingleton<IFileScanner, FileScanner>();
        services.AddSingleton<ITextExtractor, TextExtractor>();
        services.AddSingleton<IndexingService>();
        services.AddSingleton<SearchService>();
        services.AddTransient<MainView>();

        return services.BuildServiceProvider();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = BuildServices();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // ПК: вікно з MainView усередині
            desktop.MainWindow = new MainWindow { Content = services.GetRequiredService<MainView>() };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            // Android: MainView на весь екран
            activity.MainViewFactory = () => services.GetRequiredService<MainView>();
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            single.MainView = services.GetRequiredService<MainView>();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
