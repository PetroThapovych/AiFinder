using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

public interface IEmbeddingService
{
    float[] EmbedText(string text);
}

public class OnnxEmbeddingService : IEmbeddingService
{
    // модель вантажиться при першому використанні: на Android файли спершу копіюються з APK
    private readonly Lazy<(InferenceSession Session, Tokenizer Tokenizer)> _model;
    private InferenceSession _session => _model.Value.Session;
    private Tokenizer _tokenizer => _model.Value.Tokenizer;

    public OnnxEmbeddingService(string modelPath, string sentencePiecePath)
    {
        _model = new(() =>
        {
            using var tok = File.OpenRead(sentencePiecePath);
            return (new InferenceSession(modelPath), SentencePieceTokenizer.Create(tok));
        });
    }

    // XLM-R: id у Hugging Face = id SentencePiece + 1; <s>=0, </s>=2, <unk>=3.
    // Токени 1 і 2 з сирого виходу відкидаємо (токенізатор міг додати <s>/</s> сам).
    private long[] Tokenize(string text)
    {
        var ids = new List<long> { 0 }; // <s>

        var raw = _tokenizer.EncodeToIds(text)
            .Where(i => i != 1 && i != 2)
            .Take(254);

        foreach (var id in raw)
            ids.Add(id == 0 ? 3 : id + 1);

        ids.Add(2); // </s>
        return ids.ToArray();
    }

    public float[] EmbedText(string text)
    {
        var ids = Tokenize(text);
        int len = ids.Length;

        var inputIds = new DenseTensor<long>(new[] { 1, len });
        var mask = new DenseTensor<long>(new[] { 1, len });
        var typeIds = new DenseTensor<long>(new[] { 1, len }); // усі нулі

        for (int i = 0; i < len; i++)
        {
            inputIds[0, i] = ids[i];
            mask[0, i] = 1;
        }

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask)
        };

        // token_type_ids додаємо лише якщо модель його вимагає
        if (_session.InputMetadata.ContainsKey("token_type_ids"))
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", typeIds));

        using var results = _session.Run(inputs);

        var output = results.First().AsTensor<float>(); // [1, seq, dim]
        return Normalize(MeanPool(output, len));
    }

    private static float[] MeanPool(Tensor<float> t, int len)
    {
        int dim = t.Dimensions[2];
        var v = new float[dim];
        for (int i = 0; i < len; i++)
            for (int d = 0; d < dim; d++)
                v[d] += t[0, i, d];
        for (int d = 0; d < dim; d++) v[d] /= len;
        return v;
    }

    private static float[] Normalize(float[] v)
    {
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / norm).ToArray();
    }
}
