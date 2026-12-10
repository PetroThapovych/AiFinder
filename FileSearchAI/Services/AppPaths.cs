// Шляхи до моделей і до бази. Платформи можуть їх перевизначити (див. FileSearchAI.Android/Application.cs).
public static class AppPaths
{
    // Файли моделей, потрібні застосунку (квантизовані версії)
    public static readonly string[] ModelFiles =
    {
        "e5_q.onnx",                  // multilingual-e5-small, int8: документи
        "sentencepiece.bpe.model",    // токенізатор e5
        "clip_vision_fp16.onnx",      // CLIP ViT-B/32, зображення, fp16 (uint8 помітно гірший)
        "mclip_text_q.onnx",          // багатомовний текстовий CLIP, int8
        "mclip_vocab.txt",            // токенізатор багатомовного CLIP
        "mclip_dense.safetensors"     // проєкція 768 -> 512 для багатомовного CLIP
    };

    // ПК: моделі поруч із програмою. Android: внутрішнє сховище застосунку.
    public static string ModelDirectory { get; set; } =
        Path.Combine(AppContext.BaseDirectory, "Assets", "Models");

    // Підготовка моделей перед першим використанням (Android: копіювання з APK). На ПК не потрібна.
    public static Action? PrepareModels { get; set; }

    // Системна кнопка «Назад» на головному екрані (Android: згорнути застосунок). На ПК не потрібна.
    public static Action? ExitApp { get; set; }

    public static string Model(string name) => Path.Combine(ModelDirectory, name);

    public static Stream OpenModel(string name) => File.OpenRead(Model(name));

    // Windows: %LOCALAPPDATA%\FileSearchAI, Linux: ~/.local/share/FileSearchAI, Android: сховище застосунку
    public static string AppDataDirectory
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FileSearchAI");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
