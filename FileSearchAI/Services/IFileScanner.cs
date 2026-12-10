using System.Runtime.CompilerServices;
using Avalonia.Platform.Storage;
using FileSearchAI.Models;

public interface IFileScanner
{
    // Обхід папки, яку обрав користувач (на ПК і на Android через системний діалог)
    IAsyncEnumerable<FileRecord> ScanFolderAsync(IStorageFolder root, ScanResult result,
        CancellationToken ct = default);

    // Обхід звичайних шляхів (кнопка «Весь пристрій»; на Android потрібен дозвіл на всі файли)
    IAsyncEnumerable<FileRecord> ScanPathsAsync(IReadOnlyList<string> roots, ScanResult result,
        CancellationToken ct = default);
}

// Що з'ясувалося під час обходу. Заповнюється, поки йде перелік файлів.
public class ScanResult
{
    public List<string> Roots { get; } = new();          // шляхи кореневих папок
    public List<FolderRecord> Folders { get; } = new();  // усі папки з розміром і кількістю файлів
    public List<string> FailedFolders { get; } = new();  // папки, вміст яких не вдалося прочитати
}

// Рекурсивний обхід. Вибрана папка — через API сховища Avalonia (на Android це Storage Access
// Framework, звичайний Directory.EnumerateFiles там не працює). Шляхи пристрою — через System.IO.
public class FileScanner : IFileScanner
{
    // Службові папки, у яких немає нічого цікавого для пошуку
    private static readonly HashSet<string> SkipDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "$RECYCLE.BIN", "System Volume Information", "cache", "thumbnails"
    };

    public async IAsyncEnumerable<FileRecord> ScanFolderAsync(IStorageFolder root, ScanResult result,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        result.Roots.Add(PathOf(root));
        await foreach (var f in Walk(root, result, null, ct))
            yield return f;
    }

    public async IAsyncEnumerable<FileRecord> ScanPathsAsync(IReadOnlyList<string> roots, ScanResult result,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var root in roots)
        {
            var dir = new DirectoryInfo(root);
            if (!dir.Exists) continue;
            result.Roots.Add(dir.FullName);
            // обхід файлової системи синхронний, тож виносимо його з потоку виклику
            foreach (var f in WalkLocal(dir, result, null, ct))
            {
                yield return f;
                await Task.Yield();
            }
        }
    }

    private static string PathOf(IStorageItem item) => item.TryGetLocalPath() ?? item.Path.AbsoluteUri;

    // ---------- вибрана папка (IStorageFolder) ----------

    // parent — запис батьківської папки, до якого додаються розмір і кількість файлів
    private static async IAsyncEnumerable<FileRecord> Walk(
        IStorageFolder folder, ScanResult result, FolderRecord? parent,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var me = new FolderRecord { Path = PathOf(folder), Name = folder.Name, Modified = DateTime.MinValue };

        var items = new List<IStorageItem>();
        try
        {
            await foreach (var item in folder.GetItemsAsync())
                items.Add(item);
        }
        catch (Exception ex) // недоступна папка не зупиняє сканування
        {
            System.Diagnostics.Debug.WriteLine($"[scan] {folder.Name}: {ex.Message}");
            result.FailedFolders.Add(me.Path);
        }

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();

            if (item is IStorageFolder sub)
            {
                await foreach (var f in Walk(sub, result, me, ct))
                    yield return f;
            }
            else if (item is IStorageFile file)
            {
                FileRecord? record = null;
                try
                {
                    var props = await file.GetBasicPropertiesAsync();
                    record = new FileRecord
                    {
                        // ПК: локальний шлях; Android: content:// URI
                        Path = PathOf(file),
                        Name = file.Name,
                        Type = System.IO.Path.GetExtension(file.Name).ToLowerInvariant(),
                        Size = (long)(props.Size ?? 0),
                        Modified = props.DateModified?.UtcDateTime ?? DateTime.MinValue
                    };
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[scan] {file.Name}: {ex.Message}");
                }
                if (record != null)
                {
                    AddFile(me, record);
                    yield return record;
                }
            }
            item.Dispose();
        }

        Finish(me, parent, result);
    }

    // ---------- шляхи пристрою (System.IO) ----------

    private static IEnumerable<FileRecord> WalkLocal(
        DirectoryInfo dir, ScanResult result, FolderRecord? parent, CancellationToken ct)
    {
        var me = new FolderRecord { Path = dir.FullName, Name = dir.Name, Modified = DateTime.MinValue };

        FileSystemInfo[] items;
        try
        {
            items = dir.GetFileSystemInfos();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[scan] {dir.FullName}: {ex.Message}");
            result.FailedFolders.Add(me.Path);
            items = Array.Empty<FileSystemInfo>();
        }

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (IsSkipped(item)) continue;

            if (item is DirectoryInfo sub)
            {
                foreach (var f in WalkLocal(sub, result, me, ct))
                    yield return f;
            }
            else if (item is FileInfo file)
            {
                FileRecord record;
                try
                {
                    record = new FileRecord
                    {
                        Path = file.FullName,
                        Name = file.Name,
                        Type = file.Extension.ToLowerInvariant(),
                        Size = file.Length,
                        Modified = file.LastWriteTimeUtc
                    };
                }
                catch (Exception ex) // файл зник або недоступний
                {
                    System.Diagnostics.Debug.WriteLine($"[scan] {file.FullName}: {ex.Message}");
                    continue;
                }
                AddFile(me, record);
                yield return record;
            }
        }

        Finish(me, parent, result);
    }

    // Приховані й службові файли та папки, символьні посилання (щоб не зациклитися),
    // Android/data і Android/obb (дані інших програм, доступу туди все одно немає)
    private static bool IsSkipped(FileSystemInfo item)
    {
        if (item.Name.StartsWith('.')) return true;
        try
        {
            var a = item.Attributes;
            if ((a & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                return true;
        }
        catch { return true; }

        if (item is DirectoryInfo d)
        {
            if (SkipDirNames.Contains(d.Name)) return true;
            if (d.Parent?.Name == "Android" && d.Name is "data" or "obb") return true;
        }
        return false;
    }

    // ---------- спільне ----------

    private static void AddFile(FolderRecord folder, FileRecord file)
    {
        folder.Size += file.Size;
        folder.FileCount++;
        if (file.Modified > folder.Modified) folder.Modified = file.Modified;
    }

    // вміст обійдено: розмір відомий, передаємо його батьківській папці
    private static void Finish(FolderRecord me, FolderRecord? parent, ScanResult result)
    {
        result.Folders.Add(me);
        if (parent is null) return;
        parent.Size += me.Size;
        parent.FileCount += me.FileCount;
        if (me.Modified > parent.Modified) parent.Modified = me.Modified;
    }
}
