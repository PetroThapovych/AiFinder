using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SLImage = SixLabors.ImageSharp.Image;
using SLSize = SixLabors.ImageSharp.Size;
using SLResizeMode = SixLabors.ImageSharp.Processing.ResizeMode;

public interface IClipService
{
    float[] EmbedImage(Stream image);
    float[] EmbedText(string text);
}

public class ClipService : IClipService
{
    private static readonly float[] Mean = { 0.48145466f, 0.4578275f, 0.40821073f };
    private static readonly float[] Std = { 0.26862954f, 0.26130258f, 0.27577711f };

    // моделі вантажаться при першому використанні, щоб не гальмувати запуск
    private readonly Lazy<InferenceSession> _vision =
        new(() => new InferenceSession(AppPaths.Model("clip_vision_fp16.onnx")));

    // запити будь-якою мовою (українська тощо) у просторі CLIP
    private readonly Lazy<MultilingualClipTextEncoder> _text =
        new(MultilingualClipTextEncoder.FromAssets);

    public float[] EmbedImage(Stream image)
    {
        using var img = SLImage.Load<Rgb24>(image);

        img.Mutate(x => x
            .AutoOrient()
            .Resize(new ResizeOptions
            {
                Size = new SLSize(224, 224),
                Mode = SLResizeMode.Crop,
                Sampler = KnownResamplers.Bicubic
            }));

        var tensor = new DenseTensor<float>(new[] { 1, 3, 224, 224 });
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < 224; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < 224; x++)
                {
                    var p = row[x];
                    tensor[0, 0, y, x] = (p.R / 255f - Mean[0]) / Std[0];
                    tensor[0, 1, y, x] = (p.G / 255f - Mean[1]) / Std[1];
                    tensor[0, 2, y, x] = (p.B / 255f - Mean[2]) / Std[2];
                }
            }
        });

        using var res = _vision.Value.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor("pixel_values", tensor)
        });
        return Normalize(GetOutput(res, "image_embeds"));
    }

    public float[] EmbedText(string text) => _text.Value.Embed(text);

    private static float[] GetOutput(IEnumerable<DisposableNamedOnnxValue> res, string name)
    {
        var v = res.FirstOrDefault(r => r.Name == name)
            ?? throw new InvalidOperationException(
                $"У моделі немає виходу '{name}'. Є: {string.Join(", ", res.Select(r => r.Name))}");
        return v.AsEnumerable<float>().ToArray();
    }

    private static float[] Normalize(float[] v)
    {
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / norm).ToArray();
    }
}
