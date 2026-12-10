// Те, що на різних платформах робиться по-різному. Значення за замовчуванням — для ПК;
// Android перевизначає їх у FileSearchAI.Android (Application.cs, DeviceAccess.cs).
public static class PlatformHooks
{
    // Чи є кнопка «Весь пристрій». iOS: ні — застосунки бачать лише папки, вибрані у «Файлах».
    public static bool SupportsDeviceIndexing { get; set; } = true;

    // Папки, які індексує кнопка «Весь пристрій».
    // ПК: стандартні папки користувача (уся домашня тека — це тисячі службових файлів програм).
    // Android: уся спільна пам'ять (/storage/emulated/0).
    public static Func<IReadOnlyList<string>> DeviceRoots { get; set; } = DefaultDesktopRoots;

    // Чи є дозвіл читати DeviceRoots. ПК: завжди так.
    public static Func<bool> HasDeviceAccess { get; set; } = () => true;

    // Попросити дозвіл (Android: відкриває налаштування «Доступ до всіх файлів» і чекає,
    // поки користувач його ввімкне). true — дозвіл є.
    public static Func<Task<bool>> RequestDeviceAccess { get; set; } = () => Task.FromResult(true);

    // Тривала робота, яку система не повинна зупиняти (Android: foreground-сервіс зі сповіщенням).
    public static IBackgroundWork BackgroundWork { get; set; } = new NoBackgroundWork();

    // Android: content://...primary%3ADocuments%2Fa.txt -> /storage/emulated/0/Documents/a.txt.
    // Потрібно, щоб прибрати з індексу старі записи вибраних раніше папок, коли той самий файл
    // уже проіндексовано звичайним шляхом. null — відповідника немає.
    public static Func<string, string?> ContentToLocalPath { get; set; } = _ => null;

    private static IReadOnlyList<string> DefaultDesktopRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        // Linux: деякі з них можуть збігатися з домашньою текою — її не беремо цілком
        return candidates
            .Where(p => !string.IsNullOrEmpty(p) && p != home && Directory.Exists(p))
            .Distinct()
            .ToList();
    }
}

public interface IBackgroundWork
{
    void Start(string text);
    void Update(string text);
    void Stop();
}

public class NoBackgroundWork : IBackgroundWork
{
    public void Start(string text) { }
    public void Update(string text) { }
    public void Stop() { }
}
