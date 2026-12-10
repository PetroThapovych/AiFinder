// Динамічний вибір кількості результатів: softmax оцінок -> відсікання за накопиченою
// ймовірністю + нормована ентропія як міра впевненості пошуку.

// Усі параметри в одному місці, щоб їх було зручно підбирати
public static class SearchTuning
{
    // false — стара поведінка з фіксованим топ-N (для порівняння)
    public static bool UseDynamicCutoff = true;

    // налагоджувальний рядок з оцінками, H і кількістю відібраних результатів
    public static bool DebugOutput = true;

    // --- документи й папки (e5) ---
    public const int K = 10;              // скільки найкращих кандидатів бере участь у softmax
    public const float T = 0.04f;         // температура softmax (підібрано: 0.02 давала 1 результат там, де підходять кілька)
    public const float P = 0.80f;         // поріг накопиченої ймовірності
    public const int MinResults = 1;
    public const int MaxResults = 5;
    public const float HMax = 0.95f;      // вище — «оцінки майже однакові», потрібен збіг слів

    // --- фото (CLIP) ---
    public const int KImg = 10;
    public const float TImg = 0.01f;
    public const float PImg = 0.80f;
    public const int MinImgResults = 1;
    public const int MaxImgResults = 5;
    public const float MinImgScore = 0.26f; // найкраще фото нижче — фото не показуємо (підібрано: нерелевантні ≤0.25, збіги ≥0.27)

    // --- фіксований топ-N (коли UseDynamicCutoff = false) ---
    public const int FixedTopFiles = 10;
    public const int FixedTopFolders = 5;
    public const int FixedTopImages = 8;
}

public static class ResultCutoff
{
    // Indices — індекси відібраних елементів (від найкращого); Entropy — нормована ентропія 0..1;
    // Probabilities — softmax-ймовірності всіх кандидатів (для налагодження)
    public record Selection(int[] Indices, float Entropy, float[] Probabilities);

    // sortedScores — оцінки кандидатів, відсортовані за спаданням (вже обрізані до топ-K).
    // Додаємо результати від найкращого, доки сума ймовірностей не досягне cumulative;
    // щонайменше minResults, щонайбільше maxResults.
    public static Selection Select(IReadOnlyList<float> sortedScores, float temperature,
        float cumulative, int minResults, int maxResults)
    {
        int n = sortedScores.Count;
        if (n == 0) return new Selection(Array.Empty<int>(), 0, Array.Empty<float>());

        // softmax з відніманням максимуму для числової стійкості
        double max = sortedScores[0];
        for (int i = 1; i < n; i++) max = Math.Max(max, sortedScores[i]);
        var exp = new double[n];
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            exp[i] = Math.Exp((sortedScores[i] - max) / temperature);
            sum += exp[i];
        }
        var p = exp.Select(e => (float)(e / sum)).ToArray();

        // нормована ентропія: 0 — уся ймовірність на одному, 1 — рівномірно
        double h = 0;
        foreach (var pi in p)
            if (pi > 0) h -= pi * Math.Log(pi);
        float entropy = n > 1 ? (float)(h / Math.Log(n)) : 0f;

        // відсікання за накопиченою ймовірністю
        var picked = new List<int>();
        double acc = 0;
        for (int i = 0; i < n && picked.Count < maxResults; i++)
        {
            if (picked.Count >= minResults && acc >= cumulative) break;
            picked.Add(i);
            acc += p[i];
        }
        return new Selection(picked.ToArray(), entropy, p);
    }
}
