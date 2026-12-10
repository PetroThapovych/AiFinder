using Avalonia.Platform.Storage;
using FileSearchAI.Models;
using SQLite;

// Прогрес індексації: скільки файлів перевірено, скільки з них (пере)індексовано, поточний файл
public record IndexProgress(int Checked, int Indexed, string Current);

public class IndexingService
{
    private const int MaxChunksPerFile = 60; // запобіжник для величезних файлів
    private static readonly HashSet<string> ImageExts =
        new() { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp" };

    private readonly SQLiteAsyncConnection _db;
    private readonly IEmbeddingService _embed;
    private readonly IFileScanner _scanner;
    private readonly ITextExtractor _extractor;
    private readonly IClipService _clip;
    private readonly IFileAccess _files;

    public IndexingService(SQLiteAsyncConnection db, IEmbeddingService embed,
        IFileScanner scanner, ITextExtractor extractor, IClipService clip, IFileAccess files)
    {
        _files = files;
        _db = db;
        _embed = embed;
        _scanner = scanner;
        _extractor = extractor;
        _clip = clip;
    }

    // Індексація папки, вибраної через системний діалог
    public Task IndexFolderAsync(IStorageFolder folder, IProgress<IndexProgress>? progress = null,
        CancellationToken ct = default)
    {
        var result = new ScanResult();
        return IndexAsync(_scanner.ScanFolderAsync(folder, result, ct), result, progress, ct);
    }

    // Індексація звичайних шляхів (кнопка «Весь пристрій» і фонове оновлення при запуску)
    public Task IndexPathsAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress = null,
        CancellationToken ct = default)
    {
        var result = new ScanResult();
        return IndexAsync(_scanner.ScanPathsAsync(roots, result, ct), result, progress, ct);
    }

    private async Task IndexAsync(IAsyncEnumerable<FileRecord> scan, ScanResult result,
        IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        await _db.CreateTableAsync<FileRecord>();
        await _db.CreateTableAsync<ChunkRecord>();
        await _db.CreateTableAsync<FolderRecord>();
        int count = 0, checkedCount = 0;
        var seen = new HashSet<string>();
        var lastReport = DateTime.MinValue;

        await foreach (var file in scan)
        {
            seen.Add(file.Path);
            checkedCount++;
            // прогрес не частіше ніж раз на 0,3 с: файлів можуть бути десятки тисяч
            if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(300))
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(new IndexProgress(checkedCount, count, file.Name));
            }

            var existing = await _db.Table<FileRecord>()
                .Where(f => f.Path == file.Path)
                .FirstOrDefaultAsync();

            // файл не змінювався з минулої індексації, пропускаємо
            // (але переіндексуємо, якщо відтоді навчилися краще читати такий тип, напр. .xlsx)
            file.ExtractorVersion = TextExtractor.VersionFor(file.Type);
            if (existing != null && existing.Modified == file.Modified
                && existing.ExtractorVersion >= file.ExtractorVersion)
                continue;

            var text = await _extractor.ExtractAsync(file.Path, file.Type, ct);

            // фото: рахуємо CLIP-вектор
            if (ImageExts.Contains(file.Type))
            {
                try
                {
                    await using var img = await _files.OpenReadAsync(file.Path);
                    file.Embedding = ToBytes(_clip.EmbedImage(img));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[clip] {file.Path}: {ex.Message}");
                }
            }

            if (existing != null)
            {
                file.Id = existing.Id;
                await _db.UpdateAsync(file);
                await _db.ExecuteAsync("DELETE FROM ChunkRecord WHERE FileId = ?", file.Id);
            }
            else
            {
                await _db.InsertAsync(file); // після цього file.Id заповнено
            }

            if (file.Embedding != null) // фото: текстових фрагментів немає
            {
                count++;
                continue;
            }

            var parts = Chunker.Split(text).Take(MaxChunksPerFile).ToList();
            if (parts.Count == 0) parts.Add(""); // файл без тексту шукається хоча б за назвою

            var chunks = new List<ChunkRecord>();
            for (int i = 0; i < parts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var vector = _embed.EmbedText($"passage: {file.Name}. {parts[i]}");
                chunks.Add(new ChunkRecord
                {
                    FileId = file.Id,
                    Index = i,
                    Text = parts[i],
                    Embedding = ToBytes(vector)
                });
            }
            await _db.InsertAllAsync(chunks);
            count++;
        }

        progress?.Report(new IndexProgress(checkedCount, count, "збереження папок"));
        await SaveFoldersAsync(result, ct);
        await RemoveMissingAsync(result, seen);
        progress?.Report(new IndexProgress(checkedCount, count, ""));
    }

    // Прибирає з індексу файли й папки, яких під час обходу вже не було.
    // Чіпаємо лише те, що лежить у щойно обійдених кореневих папках і не в папках,
    // які не вдалося прочитати (там файли могли просто не потрапити в перелік).
    private async Task RemoveMissingAsync(ScanResult result, HashSet<string> seenFiles)
    {
        var seenFolders = result.Folders.Select(f => f.Path).ToHashSet();

        bool Covered(string path) =>
            result.Roots.Any(r => IsUnder(path, r)) && !result.FailedFolders.Any(f => IsUnder(path, f));

        // Android: старий запис вибраної колись папки (content://), якщо той самий файл
        // тепер обійдено звичайним шляхом, — дубль (або файл видалено)
        bool Stale(string path, HashSet<string> seen)
        {
            if (Covered(path)) return !seen.Contains(path);
            return path.StartsWith("content://")
                   && PlatformHooks.ContentToLocalPath(path) is { } local && Covered(local);
        }

        var files = await _db.QueryAsync<FileRecord>("SELECT Id, Path FROM FileRecord");
        var folders = await _db.QueryAsync<FolderRecord>("SELECT Id, Path FROM FolderRecord");
        var goneFiles = files.Where(f => Stale(f.Path, seenFiles)).Select(f => f.Id).ToList();
        var goneFolders = folders.Where(f => Stale(f.Path, seenFolders)).Select(f => f.Id).ToList();
        if (goneFiles.Count == 0 && goneFolders.Count == 0) return;

        await _db.RunInTransactionAsync(db =>
        {
            foreach (var id in goneFiles)
            {
                db.Execute("DELETE FROM ChunkRecord WHERE FileId = ?", id);
                db.Execute("DELETE FROM FileRecord WHERE Id = ?", id);
            }
            foreach (var id in goneFolders)
                db.Execute("DELETE FROM FolderRecord WHERE Id = ?", id);
        });
    }

    // Чи лежить path у папці root (або це вона сама).
    // Локальні шляхи: root + "/". Android content://: дочірній документ має id "<root>%2F...".
    private static bool IsUnder(string path, string root)
    {
        if (path == root) return true;
        if (!path.StartsWith(root, StringComparison.Ordinal)) return false;
        var rest = path.AsSpan(root.Length);
        return rest.StartsWith("/") || rest.StartsWith("\\") || rest.StartsWith("%2F", StringComparison.OrdinalIgnoreCase);
    }

    // Папки: розмір і кількість файлів оновлюємо завжди, вектор назви рахуємо лише для нових
    private async Task SaveFoldersAsync(ScanResult result, CancellationToken ct)
    {
        foreach (var folder in result.Folders)
        {
            ct.ThrowIfCancellationRequested();
            var existing = await _db.Table<FolderRecord>()
                .Where(f => f.Path == folder.Path)
                .FirstOrDefaultAsync();

            if (existing?.Embedding != null && existing.Name == folder.Name)
                folder.Embedding = existing.Embedding;
            else
                folder.Embedding = ToBytes(_embed.EmbedText($"passage: {folder.Name}"));

            if (existing != null)
            {
                folder.Id = existing.Id;
                await _db.UpdateAsync(folder);
            }
            else
            {
                await _db.InsertAsync(folder);
            }
        }
    }

    private static byte[] ToBytes(float[] v)
    {
        var bytes = new byte[v.Length * 4];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}
