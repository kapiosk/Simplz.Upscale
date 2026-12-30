using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Simplz.Upscale.Web.Cars;

/// <summary>
/// Finds number plates in a frame with a YOLOv9 model from open-image-models (MIT), which is part of the container image.
/// </summary>
public sealed class PlateFinder(string model, int threads) : IDisposable
{
    private const int Side = 608, W = Follow.Width, H = Follow.Height;
    private const float Sure = 0.3f;
    private const int EachRun = 2;

    // Plates are small, so each frame is also searched in overlapping pieces.
    private static readonly (int X, int Y, int W, int H)[] Pieces =
    [
        (0, 0, W, H),
        .. from y in (int[])[0, 440] from x in (int[])[0, 427, 854, 1280] select (x, y, 640, 640),
        (0, 0, 1080, 1080), (420, 0, 1080, 1080), (840, 0, 1080, 1080)
    ];

    private readonly InferenceSession _session = new(model, new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = EachRun, InterOpNumThreads = 1 });

    public int FramesAtOnce { get; } = Math.Max(1, threads / 4);

    public List<Box>[] Find(byte[][] frames)
    {
        var found = new List<Box>[frames.Length * Pieces.Length];
        Parallel.For(0, found.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads / EachRun) }, i =>
            found[i] = FindIn(frames[i / Pieces.Length], Pieces[i % Pieces.Length]));
        return [.. Enumerable.Range(0, frames.Length).Select(f => Merge(found[(f * Pieces.Length)..((f + 1) * Pieces.Length)].SelectMany(b => b)))];
    }

    private List<Box> FindIn(byte[] frame, (int X, int Y, int W, int H) piece)
    {
        var scale = Math.Min((double)Side / piece.W, (double)Side / piece.H);
        int w = (int)Math.Round(piece.W * scale), h = (int)Math.Round(piece.H * scale), px = (Side - w) / 2, py = (Side - h) / 2;
        var small = new byte[w * h * 3];
        Picture.Resize(frame, W, H, piece.X, piece.Y, piece.X + piece.W, piece.Y + piece.H, small, w, h, sharp: false);
        var input = new float[3 * Side * Side];
        Array.Fill(input, 114 / 255f);
        for (var c = 0; c < 3; c++)
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++) input[c * Side * Side + (y + py) * Side + x + px] = small[(y * w + x) * 3 + c] / 255f;

        using var result = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputMetadata.Keys.First(), new DenseTensor<float>(input, [1, 3, Side, Side]))]);
        var rows = result.First().AsTensor<float>();
        var boxes = new List<Box>();
        for (var i = 0; i < rows.Dimensions[0]; i++) // batch, x1, y1, x2, y2, class, score
            if (rows[i, 6] >= Sure)
                boxes.Add(new Box((rows[i, 1] - px) / scale + piece.X, (rows[i, 2] - py) / scale + piece.Y, (rows[i, 3] - px) / scale + piece.X, (rows[i, 4] - py) / scale + piece.Y, rows[i, 6]));
        return boxes;
    }

    /// <summary>
    /// Several pieces can show the same plate, some only a part of it. The result covers all of them, so that no end of a
    /// plate stays readable. What is too large for a plate is left out first.
    /// </summary>
    internal static List<Box> Merge(IEnumerable<Box> boxes)
    {
        var kept = new List<Box>();
        foreach (var box in boxes.Where(Plates.HasPlateSize).OrderByDescending(b => b.Score))
        {
            var same = kept.FindIndex(k => Plates.Overlap(k, box) >= 0.3 || Plates.Shared(k, box) >= 0.6);
            if (same < 0) { kept.Add(box); continue; }
            var both = kept[same] with { X0 = Math.Min(kept[same].X0, box.X0), Y0 = Math.Min(kept[same].Y0, box.Y0), X1 = Math.Max(kept[same].X1, box.X1), Y1 = Math.Max(kept[same].Y1, box.Y1) };
            if (Plates.HasPlateSize(both)) kept[same] = both;
        }
        return kept;
    }

    public void Dispose() => _session.Dispose();
}
