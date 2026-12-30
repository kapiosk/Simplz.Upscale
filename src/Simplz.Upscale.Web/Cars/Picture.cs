namespace Simplz.Upscale.Web.Cars;

/// <summary>Resizing, blurring and drawing on RGB pictures of three bytes a pixel.</summary>
public static class Picture
{
    /// <summary>Resizes the part of a picture inside the box. "Sharp" is Lanczos, otherwise a plain average.</summary>
    public static void Resize(byte[] source, int sw, int sh, double left, double top, double right, double bottom, byte[] target, int tw, int th, bool sharp, int threads = 1)
    {
        var (columns, cw) = Weights(sw, left, right, tw, sharp);
        var (rows, rw) = Weights(sh, top, bottom, th, sharp);
        int first = rows.Min(r => r), last = rows.Max(r => r) + rw.GetLength(1);
        var middle = new float[(last - first) * tw * 3];
        var options = new ParallelOptions { MaxDegreeOfParallelism = threads };
        Parallel.For(first, last, options, y =>
        {
            int row = Math.Clamp(y, 0, sh - 1) * sw * 3, o = (y - first) * tw * 3, taps = cw.GetLength(1);
            for (var x = 0; x < tw; x++, o += 3)
            {
                float r = 0, g = 0, b = 0;
                for (var k = 0; k < taps; k++)
                {
                    var w = cw[x, k];
                    if (w == 0) continue;
                    var p = row + Math.Clamp(columns[x] + k, 0, sw - 1) * 3;
                    r += w * source[p]; g += w * source[p + 1]; b += w * source[p + 2];
                }
                middle[o] = r; middle[o + 1] = g; middle[o + 2] = b;
            }
        });
        Parallel.For(0, th, options, y =>
        {
            var line = new float[tw * 3];
            for (var k = 0; k < rw.GetLength(1); k++)
            {
                var w = rw[y, k];
                if (w == 0) continue;
                var from = middle.AsSpan((rows[y] + k - first) * tw * 3, tw * 3);
                for (var i = 0; i < line.Length; i++) line[i] += w * from[i];
            }
            var to = target.AsSpan(y * tw * 3, tw * 3);
            for (var i = 0; i < line.Length; i++) to[i] = (byte)Math.Clamp(line[i] + 0.5f, 0, 255);
        });
    }

    private static (int[] First, float[,] Weights) Weights(int size, double from, double to, int count, bool sharp)
    {
        double scale = (to - from) / count, wide = Math.Max(1, scale), reach = (sharp ? 3 : 1) * wide;
        var taps = (int)Math.Ceiling(reach) * 2 + 1;
        var first = new int[count];
        var weights = new float[count, taps];
        for (var i = 0; i < count; i++)
        {
            var centre = from + (i + 0.5) * scale;
            first[i] = (int)Math.Floor(centre - reach + 0.5);
            double sum = 0;
            for (var k = 0; k < taps; k++)
            {
                var at = first[i] + k;
                if (at < 0 || at >= size) continue; // outside the picture counts for nothing
                var d = Math.Abs(at + 0.5 - centre) / wide;
                var w = sharp ? (d < 3 ? Sinc(d) * Sinc(d / 3) : 0) : Math.Max(0, 1 - d);
                weights[i, k] = (float)w;
                sum += w;
            }
            for (var k = 0; k < taps; k++) weights[i, k] /= (float)sum;
        }
        return (first, weights);
        static double Sinc(double x) => x < 1e-9 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
    }

    /// <summary>Blurs a rectangle in place, using only what is inside it. Three averages in a row come close to a Gaussian.</summary>
    public static void Blur(byte[] rgb, int width, int x0, int y0, int x1, int y1, double sigma)
    {
        int w = x1 - x0, h = y1 - y0, reach = Math.Max(1, (int)Math.Round((Math.Sqrt(4 * sigma * sigma + 1) - 1) / 2));
        var a = new float[w * h * 3];
        var b = new float[a.Length];
        for (var y = 0; y < h; y++) for (var i = 0; i < w * 3; i++) a[y * w * 3 + i] = rgb[((y0 + y) * width + x0) * 3 + i];
        for (var pass = 0; pass < 3; pass++)
        {
            for (var y = 0; y < h; y++) for (var c = 0; c < 3; c++) Average(a, b, y * w * 3 + c, 3, w, reach);
            for (var x = 0; x < w; x++) for (var c = 0; c < 3; c++) Average(b, a, x * 3 + c, w * 3, h, reach);
        }
        for (var y = 0; y < h; y++) for (var i = 0; i < w * 3; i++) rgb[((y0 + y) * width + x0) * 3 + i] = (byte)Math.Clamp(a[y * w * 3 + i] + 0.5f, 0, 255);
    }

    private static void Average(float[] from, float[] to, int start, int step, int count, int reach)
    {
        float At(int i) => from[start + Math.Clamp(i, 0, count - 1) * step];
        double sum = 0;
        for (var k = -reach; k <= reach; k++) sum += At(k);
        for (var i = 0; i < count; i++)
        {
            to[start + i * step] = (float)(sum / (2 * reach + 1));
            sum += At(i + reach + 1) - At(i - reach);
        }
    }

    public static void Outline(byte[] rgb, int width, int height, double x0, double y0, double x1, double y1, (byte R, byte G, byte B) colour, int thick = 2)
    {
        int l = (int)x0, t = (int)y0, r = (int)x1, b = (int)y1;
        for (var y = Math.Max(0, t - thick); y < Math.Min(height, b + thick); y++)
            for (var x = Math.Max(0, l - thick); x < Math.Min(width, r + thick); x++)
                if (x < l || x >= r || y < t || y >= b) (rgb[(y * width + x) * 3], rgb[(y * width + x) * 3 + 1], rgb[(y * width + x) * 3 + 2]) = colour;
    }
}
