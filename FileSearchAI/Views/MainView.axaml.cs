using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FileSearchAI.Models;

namespace FileSearchAI.Views;

public partial class MainView : UserControl
{
    private readonly IndexingService _indexing;
    private readonly SearchService _search;
    private readonly IFileAccess _files;
    private bool _ready;
    private CancellationTokenSource? _indexCts; // не null — індексація йде

    // позначка, що весь пристрій уже індексували: тоді при запуску індекс оновлюється у фоні
    private static string DeviceIndexedFlag => Path.Combine(AppPaths.AppDataDirectory, "device_indexed");

    public MainView(IndexingService indexing, SearchService search, IFileAccess files)
    {
        InitializeComponent();
        if (!PlatformHooks.SupportsDeviceIndexing)
        {
            // iOS: лише «Індексувати папку» на всю ширину
            DeviceButton.IsVisible = false;
            Grid.SetColumnSpan(IndexButton, 2);
        }
        _indexing = indexing;
        _search = search;
        _files = files;
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var top = TopLevel.GetTopLevel(this);
        _files.Provider = top?.StorageProvider;
        SetupSystemBars(top);
        if (_ready) return;

        try
        {
            // Android: при першому запуску моделі копіюються з APK (кілька секунд)
            if (AppPaths.PrepareModels is { } prepare)
            {
                StatusLabel.Text = "Підготовка моделей...";
                await Task.Run(prepare);
            }
            StatusLabel.Text = "";
            _ready = true;
            IndexButton.IsEnabled = DeviceButton.IsEnabled = SearchButton.IsEnabled = true;

            // пристрій уже індексували й дозвіл досі є: тихо оновлюємо індекс (нові/змінені/видалені
            // файли). Пошук тим часом працює по наявному індексу.
            if (PlatformHooks.SupportsDeviceIndexing && File.Exists(DeviceIndexedFlag)
                && PlatformHooks.HasDeviceAccess())
                _ = RunIndexingAsync("Оновлення індексу", (p, ct) =>
                    _indexing.IndexPathsAsync(PlatformHooks.DeviceRoots(), p, ct));
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Помилка підготовки моделей: " + ex.Message;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_top is null) return;
        _top.BackRequested -= OnBackRequested;
        if (_top.InsetsManager is { } insets) insets.SafeAreaChanged -= OnSafeAreaChanged;
        _top = null;
    }

    private TopLevel? _top;

    // Android: вікно малюється під рядком стану й панеллю навігації (edge-to-edge),
    // тож кнопки під ними не натискаються. Відступаємо на розмір системних панелей.
    private void SetupSystemBars(TopLevel? top)
    {
        if (top is null || ReferenceEquals(top, _top)) return;
        _top = top;
        top.BackRequested += OnBackRequested;

        if (top.InsetsManager is { } insets)
        {
            // відступи ставимо самі, щоб не подвоїлись з автоматичними
            TopLevel.SetAutoSafeAreaPadding(top, false);
            TopLevel.SetAutoSafeAreaPadding(this, false);
            insets.SafeAreaChanged += OnSafeAreaChanged;
            Padding = insets.SafeAreaPadding;
        }
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) => Padding = e.SafeAreaPadding;

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (AppPaths.ExitApp is not { } exit) return;
        e.Handled = true;
        exit();
    }

    private async void OnIndexClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null || _indexCts != null) return;

            var folders = await storage.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = "Оберіть папку", AllowMultiple = false });
            if (folders.Count == 0) return;

            var folder = folders[0];
            // Android: зберігаємо постійний дозвіл на папку, щоб файли відкривалися й після перезапуску
            try { await folder.SaveBookmarkAsync(); } catch { /* на ПК не потрібно */ }

            await RunIndexingAsync("Індексація папки", (p, ct) => _indexing.IndexFolderAsync(folder, p, ct));
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Помилка: " + ex.Message;
        }
    }

    private async void OnDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (_indexCts != null) return;
        try
        {
            if (!PlatformHooks.HasDeviceAccess())
            {
                StatusLabel.Text = "Увімкніть для FileSearchAI «Доступ до всіх файлів» і поверніться назад";
                if (!await PlatformHooks.RequestDeviceAccess())
                {
                    StatusLabel.Text = "Немає дозволу на доступ до файлів. Без нього можна індексувати окремі папки.";
                    return;
                }
            }

            var roots = PlatformHooks.DeviceRoots();
            if (roots.Count == 0)
            {
                StatusLabel.Text = "Не знайдено папок для індексації";
                return;
            }

            if (await RunIndexingAsync("Індексація пристрою", (p, ct) => _indexing.IndexPathsAsync(roots, p, ct)))
                File.WriteAllText(DeviceIndexedFlag, DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Помилка: " + ex.Message;
        }
    }

    private void OnStopClicked(object? sender, RoutedEventArgs e)
    {
        _indexCts?.Cancel();
        StatusLabel.Text = "Зупинка...";
    }

    // Спільний запуск індексації: кнопки, «Стоп», прогрес у статусі й у сповіщенні (Android).
    // true — завершилася повністю (не зупинена й без помилки).
    private async Task<bool> RunIndexingAsync(string title,
        Func<IProgress<IndexProgress>, CancellationToken, Task> work)
    {
        if (_indexCts != null) return false;
        using var cts = new CancellationTokenSource();
        _indexCts = cts;
        IndexButton.IsEnabled = DeviceButton.IsEnabled = false;
        StopButton.IsVisible = true;
        StatusLabel.Text = title + "...";

        var background = PlatformHooks.BackgroundWork;
        try { background.Start(title); } catch { /* без сповіщення теж працює, поки застосунок відкритий */ }

        var progress = new Progress<IndexProgress>(p =>
        {
            if (cts.IsCancellationRequested) return;
            var line = $"Перевірено: {p.Checked}, проіндексовано: {p.Indexed}";
            StatusLabel.Text = p.Current.Length == 0 ? $"{title}: {line}" : $"{title}: {line}\n{p.Current}";
            try { background.Update(line); } catch { }
        });

        try
        {
            await Task.Run(() => work(progress, cts.Token));
            StatusLabel.Text = "Готово. " + StatusLabel.Text?.Split('\n')[0];
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusLabel.Text = "Індексацію зупинено. Уже оброблені файли збережено.";
            return false;
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Помилка: " + ex.Message;
            return false;
        }
        finally
        {
            try { background.Stop(); } catch { }
            _indexCts = null;
            StopButton.IsVisible = false;
            IndexButton.IsEnabled = _ready;
            DeviceButton.IsEnabled = _ready && PlatformHooks.SupportsDeviceIndexing;
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Search();
    }

    private void OnSearchClicked(object? sender, RoutedEventArgs e) => Search();

    private async void Search()
    {
        var query = Bar.Text;
        if (!_ready || string.IsNullOrWhiteSpace(query)) return;

        // 0 — усе, 1 — лише файли, 2 — лише папки
        var mode = ModeBox.SelectedIndex;
        bool wantFiles = mode != 2, wantFolders = mode != 1;

        try
        {
            var outcome = await Task.Run(() => _search.SearchAsync(query, wantFiles, wantFolders));

            ResultsView.ItemsSource = outcome.Folders.Cast<object>()
                .Concat(outcome.Files.Select(r => (object)r.File))
                .ToList();

            var images = !wantFiles ? new SearchService.ImageOutcome() : await Task.Run(async () =>
            {
                var result = await _search.SearchImagesAsync(query);
                foreach (var img in result.Images) img.Source = await LoadThumbnail(img.Path);
                return result;
            });
            ImagesView.ItemsSource = images.Images;
            // фото немає (або найкраще нижче MinImgScore) — ховаємо весь блок «Фото»
            PhotoHeader.IsVisible = PhotoStrip.IsVisible = images.Images.Count > 0;

            StatusLabel.Text = StatusText(outcome, images);
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Помилка: " + ex.Message;
        }
    }

    // Повідомлення для користувача + (за SearchTuning.DebugOutput) оцінки кандидатів, H і скільки відібрано
    private static string StatusText(SearchService.SearchOutcome docs, SearchService.ImageOutcome images)
    {
        if (docs.FiltersOnly)
            return $"Знайдено файлів: {docs.Files.Count}, папок: {docs.Folders.Count}, фото: {images.Images.Count}";

        var lines = new List<string>();
        int shown = docs.Files.Count + docs.Folders.Count;
        if (shown == 0 && images.Images.Count == 0)
            lines.Add("Немає впевненого збігу");
        else if (shown == 0)
            lines.Add("Немає впевненого збігу серед документів і папок");

        if (SearchTuning.DebugOutput)
        {
            if (SearchTuning.UseDynamicCutoff)
            {
                lines.Add($"Документи: H={docs.Entropy:F2}, відібрано {shown} з {docs.Candidates}");
                lines.Add($"Фото: H={images.Entropy:F2}, відібрано {images.Images.Count} з {images.Candidates}, "
                          + $"найкраще {images.BestScore:F3}");
            }
            lines.AddRange(docs.Debug.Take(SearchTuning.K));
        }
        return string.Join("\n", lines);
    }

    // мініатюра 320 px по ширині; непідтримуваний формат — показуємо без картинки
    private async Task<Bitmap?> LoadThumbnail(string path)
    {
        try
        {
            await using var s = await _files.OpenReadAsync(path);
            return Bitmap.DecodeToWidth(s, 320);
        }
        catch
        {
            return null;
        }
    }
}
