using FileSearchAI.Models;
using SQLite;

public class SearchService
{
    private readonly SQLiteAsyncConnection _db;
    private readonly IEmbeddingService _embed;
    private readonly IClipService _clip;

    public SearchService(SQLiteAsyncConnection db, IEmbeddingService embed, IClipService clip)
    {
        _db = db;
        _embed = embed;
        _clip = clip;
    }

    // Скільки файлів показувати, коли в запиті лише розширення (без слів)
    private const int ListByTypeLimit = 200;

    // Результат пошуку документів і папок для інтерфейсу
    public class SearchOutcome
    {
        public List<FolderRecord> Folders { get; } = new();
        public List<(FileRecord File, float Score)> Files { get; } = new();
        public bool FiltersOnly { get; init; }        // у запиті лише фільтри (.pdf, >10мб) — без ранжування
        public bool NoConfidentMatch { get; set; }    // відсікання відкинуло все
        public float Entropy { get; set; }            // нормована ентропія топ-K
        public int Candidates { get; set; }           // скільки кандидатів брало участь (≤ K)
        public List<string> Debug { get; } = new();   // оцінки кандидатів для налагоджувального рядка
    }

    public class ImageOutcome
    {
        public List<ImageResult> Images { get; } = new();
        public float Entropy { get; set; }
        public int Candidates { get; set; }
        public float BestScore { get; set; }
    }

    // Кандидат спільного списку: або папка, або файл
    private record Candidate(FolderRecord? Folder, FileRecord? File, float Score, bool WordMatch);

    // Пошук документів і папок. Динамічне відсікання застосовується до спільного списку
    // кандидатів, а вже потім результати групуються: спершу папки, далі файли.
    public async Task<SearchOutcome> SearchAsync(string query, bool includeFiles = true,
        bool includeFolders = true)
    {
        await _db.CreateTableAsync<FileRecord>();
        await _db.CreateTableAsync<ChunkRecord>();
        await _db.CreateTableAsync<FolderRecord>();

        var pq = ParseQuery(query);
        // папки не шукаємо, якщо в запиті є розширення файлу
        includeFolders &= pq.Exts.Count == 0;

        // лише фільтри без слів: усі такі файли/папки
        // (з фільтром розміру — найбільші першими, інакше — найновіші)
        if (pq.Text.Length == 0)
        {
            var listed = new SearchOutcome { FiltersOnly = true };
            if (includeFolders && pq.HasSizeFilter)
                listed.Folders.AddRange((await LoadFoldersAsync(pq))
                    .OrderByDescending(f => f.Size).Take(ListByTypeLimit));
            if (includeFiles)
            {
                var files = await LoadDocumentsAsync(pq);
                listed.Files.AddRange((pq.HasSizeFilter
                        ? files.OrderByDescending(f => f.Size)
                        : files.OrderByDescending(f => f.Modified))
                    .Take(ListByTypeLimit)
                    .Select(f => (f, 0f)));
            }
            return listed;
        }

        var q = _embed.EmbedText("query: " + pq.Text);
        var stems = GetStems(pq.Text);
        var folders = includeFolders ? await ScoreFoldersAsync(pq, q, stems) : new();
        var docs = includeFiles ? await ScoreFilesAsync(pq, q, stems) : new();

        var outcome = new SearchOutcome();

        // стара поведінка для порівняння: фіксовані топ-N папок і файлів
        if (!SearchTuning.UseDynamicCutoff)
        {
            var folderTop = includeFiles ? SearchTuning.FixedTopFolders : 50;
            outcome.Folders.AddRange(folders.Take(folderTop).Select(c => c.Folder!));
            outcome.Files.AddRange(docs.Take(SearchTuning.FixedTopFiles).Select(c => (c.File!, c.Score)));
            outcome.Debug.AddRange(folders.Take(2).Concat(docs.Take(5)).Select(DebugLine));
            return outcome;
        }

        var top = folders.Concat(docs)
            .OrderByDescending(c => c.Score)
            .Take(SearchTuning.K)
            .ToList();
        outcome.Candidates = top.Count;
        if (top.Count == 0)
        {
            outcome.NoConfidentMatch = true;
            return outcome;
        }

        var sel = ResultCutoff.Select(top.Select(c => c.Score).ToList(), SearchTuning.T, SearchTuning.P,
            SearchTuning.MinResults, SearchTuning.MaxResults);
        outcome.Entropy = sel.Entropy;
        for (int i = 0; i < top.Count; i++)
            outcome.Debug.Add($"{(sel.Indices.Contains(i) ? "+" : " ")} p={sel.Probabilities[i]:F2} "
                              + DebugLine(top[i]));

        var picked = sel.Indices.Select(i => top[i]).ToList();

        // висока ентропія — оцінки майже однакові. Показуємо лише тоді, коли хоч в одному
        // з відібраних результатів є збіг основи слова запиту (у назві чи тексті фрагмента)
        if (sel.Entropy > SearchTuning.HMax && !picked.Any(c => c.WordMatch))
        {
            outcome.NoConfidentMatch = true;
            return outcome;
        }

        // групування як раніше: папки, потім файли (у межах групи — за оцінкою)
        outcome.Folders.AddRange(picked.Where(c => c.Folder != null).Select(c => c.Folder!));
        outcome.Files.AddRange(picked.Where(c => c.File != null).Select(c => (c.File!, c.Score)));
        return outcome;
    }

    private static string DebugLine(Candidate c) =>
        $"{c.Score:F3} {(c.WordMatch ? "w" : "·")} {(c.Folder != null ? "📁 " + c.Folder.Name : c.File!.Name)}";

    private async Task<List<FileRecord>> LoadDocumentsAsync(ParsedQuery pq) =>
        (await _db.Table<FileRecord>().ToListAsync())
            .Where(f => f.Embedding == null)                     // фото шукаються окремо
            .Where(f => pq.Exts.Count == 0 || pq.Exts.Contains(f.Type))
            .Where(f => pq.SizeFits(f.Size))
            .ToList();

    private async Task<List<FolderRecord>> LoadFoldersAsync(ParsedQuery pq) =>
        (await _db.Table<FolderRecord>().ToListAsync())
            .Where(f => pq.SizeFits(f.Size))
            .ToList();

    // Документи: оцінка файлу = оцінка його найкращого фрагмента (косинус + лексичний бонус)
    private async Task<List<Candidate>> ScoreFilesAsync(ParsedQuery pq, float[] q, List<string> stems)
    {
        var files = (await LoadDocumentsAsync(pq)).ToDictionary(f => f.Id);
        var chunks = await _db.Table<ChunkRecord>().ToListAsync();

        var best = new Dictionary<int, (float Score, string Text, bool Match)>();
        foreach (var c in chunks)
        {
            if (!files.TryGetValue(c.FileId, out var file)) continue;

            var bonus = LexicalBonus(stems, file.Name, c.Text);
            float score = Dot(q, ToFloats(c.Embedding)) + bonus;
            if (!best.TryGetValue(c.FileId, out var cur) || score > cur.Score)
                best[c.FileId] = (score, c.Text, bonus > 0);
        }

        return best
            .OrderByDescending(kv => kv.Value.Score)
            .Select(kv =>
            {
                var f = files[kv.Key];
                f.Snippet = Shorten(kv.Value.Text);
                return new Candidate(null, f, kv.Value.Score, kv.Value.Match);
            })
            .ToList();
    }

    // Папки: за змістом назви (e5) + збіг слів у назві
    private async Task<List<Candidate>> ScoreFoldersAsync(ParsedQuery pq, float[] q, List<string> stems)
    {
        var result = new List<Candidate>();
        foreach (var f in await LoadFoldersAsync(pq))
        {
            var bonus = LexicalBonus(stems, f.Name, "");
            f.Score = (f.Embedding is null ? 0 : Dot(q, ToFloats(f.Embedding))) + bonus;
            result.Add(new Candidate(f, null, f.Score, bonus > 0));
        }
        return result.OrderByDescending(c => c.Score).ToList();
    }

    // Пошук фото через CLIP (запит англійською)
    public async Task<ImageOutcome> SearchImagesAsync(string query)
    {
        await _db.CreateTableAsync<FileRecord>();
        var outcome = new ImageOutcome();
        var pq = ParseQuery(query);
        var text = pq.Text;
        var images = (await _db.Table<FileRecord>().ToListAsync())
            .Where(f => f.Embedding != null)
            .Where(f => pq.Exts.Count == 0 || pq.Exts.Contains(f.Type))
            .Where(f => pq.SizeFits(f.Size))
            .ToList();
        if (images.Count == 0 || (text.Length == 0 && pq.Exts.Count == 0 && !pq.HasSizeFilter)) return outcome;

        // лише фільтри (напр. ".jpg" чи ">5мб"): усі такі фото
        if (text.Length == 0)
        {
            outcome.Images.AddRange((pq.HasSizeFilter
                    ? images.OrderByDescending(f => f.Size)
                    : images.OrderByDescending(f => f.Modified))
                .Take(ListByTypeLimit)
                .Select(f => new ImageResult { Name = f.Name, Path = f.Path, Size = f.Size }));
            return outcome;
        }

        var q = _clip.EmbedText("a photo of " + text);
        var stems = GetStems(text);
        var scored = images
            .Select(f => new ImageResult
            {
                Name = f.Name,
                Path = f.Path,
                Size = f.Size,
                // CLIP-схожість + бонус за збіг слів запиту в назві файлу
                // (працює й для українських запитів, яких CLIP не розуміє)
                Score = Dot(q, ToFloats(f.Embedding!)) + LexicalBonus(stems, f.Name, "")
            })
            .OrderByDescending(r => r.Score)
            .ToList();

        if (!SearchTuning.UseDynamicCutoff)
        {
            outcome.Images.AddRange(scored.Take(SearchTuning.FixedTopImages));
            return outcome;
        }

        var top = scored.Take(SearchTuning.KImg).ToList();
        outcome.Candidates = top.Count;
        outcome.BestScore = top[0].Score;
        var sel = ResultCutoff.Select(top.Select(r => r.Score).ToList(), SearchTuning.TImg, SearchTuning.PImg,
            SearchTuning.MinImgResults, SearchTuning.MaxImgResults);
        outcome.Entropy = sel.Entropy;

        // найкраще фото надто слабке — фото не показуємо зовсім (без перевірки збігу слів)
        if (outcome.BestScore < SearchTuning.MinImgScore) return outcome;

        outcome.Images.AddRange(sel.Indices.Select(i => top[i]));
        return outcome;
    }

    // Розібраний запит: слова, розширення, межі розміру в байтах
    public class ParsedQuery
    {
        public string Text { get; init; } = "";
        public HashSet<string> Exts { get; init; } = new();
        public long? MinSize { get; set; }
        public long? MaxSize { get; set; }
        public bool HasSizeFilter => MinSize != null || MaxSize != null;
        public bool SizeFits(long size) =>
            (MinSize is not { } min || size >= min) && (MaxSize is not { } max || size <= max);
    }

    // ".pdf договір" -> ("договір", {".pdf"}); також "*.pdf" і кілька розширень: ".jpg .png" / ".jpg,.png".
    // Розмір: ">10мб", "<500kb", ">=1gb", "<= 2 гб" (одиниці б/кб/мб/гб або b/kb/mb/gb).
    public static ParsedQuery ParseQuery(string query)
    {
        var exts = new HashSet<string>();
        var words = new List<string>();
        long? min = null, max = null;
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];

            // "> 10мб" з пробілом: склеюємо оператор із наступним токеном
            if (token is ">" or "<" or ">=" or "<=" && i + 1 < tokens.Length
                && SizeFormat.Parse(tokens[i + 1]) != null)
                token += tokens[++i];

            // ">10 мб": одиниця окремим словом
            if ((token.StartsWith('>') || token.StartsWith('<')) && i + 1 < tokens.Length
                && !char.IsDigit(tokens[i + 1][0]) && SizeFormat.Parse("1" + tokens[i + 1]) != null)
                token += tokens[++i];

            if (TryParseSize(token, out var op, out var bytes))
            {
                if (op[0] == '>') min = op == ">" ? bytes + 1 : bytes;
                else max = op == "<" ? bytes - 1 : bytes;
                continue;
            }

            var parts = token.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0 && parts.All(IsExtension))
                foreach (var p in parts) exts.Add("." + p.TrimStart('*', '.').ToLowerInvariant());
            else
                words.Add(token);
        }
        return new ParsedQuery { Text = string.Join(' ', words), Exts = exts, MinSize = min, MaxSize = max };
    }

    // ">10мб" -> (">", 10485760)
    private static bool TryParseSize(string token, out string op, out long bytes)
    {
        op = token.StartsWith(">=") || token.StartsWith("<=") ? token[..2]
           : token.StartsWith('>') || token.StartsWith('<') ? token[..1]
           : "";
        bytes = 0;
        if (op.Length == 0) return false;
        var size = SizeFormat.Parse(token[op.Length..]);
        if (size is null) return false;
        bytes = size.Value;
        return true;
    }

    // ".pdf", "*.pdf": крапка й 1–8 літер/цифр
    private static bool IsExtension(string t)
    {
        if (t.StartsWith('*')) t = t[1..];
        return t.Length is >= 2 and <= 9 && t[0] == '.' && t[1..].All(char.IsLetterOrDigit);
    }

    private static string Shorten(string s)
    {
        s = s.Replace('\n', ' ').Trim();
        return s.Length > 160 ? s[..160] + "…" : s;
    }

    private static readonly HashSet<string> StopWords = new()
    {
        "щодо", "який", "яка", "які", "якщо", "цього", "цьому", "також", "тощо"
    };

    // основи слів запиту: «сигнали» -> «сигна», щоб збігатися з «сигнал», «сигналів»
    private static List<string> GetStems(string query) =>
        query.ToLowerInvariant()
            .Split(new[] { ' ', ',', '.', ';', ':', '-', '_', '(', ')' },
                   StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4 && !StopWords.Contains(w))
            .Select(w => w.Length > 5 ? w[..^2] : w.Length > 4 ? w[..^1] : w)
            .ToList();

    private static float LexicalBonus(List<string> stems, string fileName, string chunkText)
    {
        var name = fileName.ToLowerInvariant();
        var text = chunkText.ToLowerInvariant();
        float bonus = 0;
        foreach (var s in stems)
        {
            if (name.Contains(s)) bonus += 0.10f;       // збіг у назві важить більше
            else if (text.Contains(s)) bonus += 0.03f;  // збіг у тексті фрагмента
        }
        return bonus;
    }

    private static float Dot(float[] a, float[] b)
    {
        float s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s; // вектори нормалізовані => це косинусна схожість
    }

    private static float[] ToFloats(byte[] b)
    {
        var f = new float[b.Length / 4];
        Buffer.BlockCopy(b, 0, f, 0, b.Length);
        return f;
    }
}
