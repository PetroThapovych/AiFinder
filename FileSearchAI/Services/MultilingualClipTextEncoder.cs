using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

// Багатомовний текстовий енкодер CLIP (sentence-transformers/clip-ViT-B-32-multilingual-v1).
// Перетворює текст 50+ мовами (зокрема українською) у той самий 512-вимірний простір,
// що й clip_vision.onnx, тож вектори фото переіндексовувати не треба.
// Конвеєр як у sentence-transformers: DistilBERT (ONNX) -> mean pooling -> Dense 768->512 без bias.
public class MultilingualClipTextEncoder
{
    private const int MaxTokens = 128; // max_seq_length із sentence_bert_config.json

    private readonly InferenceSession _session;
    private readonly BertTokenizer _tokenizer;
    private readonly float[] _dense;   // ваги [outDim, inDim] у порядку рядків
    private readonly int _inDim, _outDim;

    public MultilingualClipTextEncoder(string onnxPath, string vocabPath, string densePath)
    {
        _session = new InferenceSession(onnxPath);
        // модель "cased": регістр не змінюємо
        _tokenizer = BertTokenizer.Create(vocabPath, new BertOptions { LowerCaseBeforeTokenization = false });
        (_dense, _outDim, _inDim) = ReadSafetensorsMatrix(densePath);
    }

    public static MultilingualClipTextEncoder FromAssets() => new(
        AppPaths.Model("mclip_text_q.onnx"),
        AppPaths.Model("mclip_vocab.txt"),
        AppPaths.Model("mclip_dense.safetensors"));

    public float[] Embed(string text)
    {
        // [CLS] ... [SEP]; токенізатор сам додає спецтокени
        var ids = _tokenizer.EncodeToIds(text).Select(i => (long)i).ToList();
        if (ids.Count > MaxTokens)
            ids = ids.Take(MaxTokens - 1).Append(ids[^1]).ToList(); // зберігаємо [SEP] у кінці
        int len = ids.Count;

        var inputIds = new DenseTensor<long>(new[] { 1, len });
        var mask = new DenseTensor<long>(new[] { 1, len });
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
        if (_session.InputMetadata.ContainsKey("token_type_ids"))
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new[] { 1, len })));

        using var results = _session.Run(inputs);
        var hidden = (results.FirstOrDefault(r => r.Name == "last_hidden_state") ?? results.First())
            .AsTensor<float>(); // [1, seq, 768]

        // mean pooling (маска вся з одиниць, бо батч з одного тексту без паддінгу)
        var pooled = new float[_inDim];
        for (int t = 0; t < len; t++)
            for (int d = 0; d < _inDim; d++)
                pooled[d] += hidden[0, t, d];
        for (int d = 0; d < _inDim; d++) pooled[d] /= len;

        // Dense: y = W x, W має форму [512, 768]
        var y = new float[_outDim];
        for (int o = 0; o < _outDim; o++)
        {
            float s = 0;
            int row = o * _inDim;
            for (int d = 0; d < _inDim; d++) s += _dense[row + d] * pooled[d];
            y[o] = s;
        }

        var norm = MathF.Sqrt(y.Sum(x => x * x));
        return y.Select(x => x / norm).ToArray();
    }

    // Формат safetensors: 8 байт довжини заголовка (LE), JSON-заголовок, далі сирі дані.
    // У файлі один тензор F32 форми [out, in].
    private static (float[] Data, int Rows, int Cols) ReadSafetensorsMatrix(string path)
    {
        var bytes = File.ReadAllBytes(path);
        long headerLen = BitConverter.ToInt64(bytes, 0);
        var header = JsonDocument.Parse(Encoding.UTF8.GetString(bytes, 8, (int)headerLen));

        var tensor = header.RootElement.EnumerateObject().First(p => p.Name != "__metadata__").Value;
        if (tensor.GetProperty("dtype").GetString() != "F32")
            throw new InvalidOperationException("Очікувався тензор F32 у " + path);

        var shape = tensor.GetProperty("shape").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        var offsets = tensor.GetProperty("data_offsets").EnumerateArray().Select(e => e.GetInt64()).ToArray();

        var data = new float[shape[0] * shape[1]];
        Buffer.BlockCopy(bytes, (int)(8 + headerLen + offsets[0]), data, 0, data.Length * 4);
        return (data, shape[0], shape[1]);
    }
}
