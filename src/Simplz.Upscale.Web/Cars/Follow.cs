using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Cars;

/// <summary>Makes a short shot in which the camera follows one car. Plates are not blurred here.</summary>
public static class Follow
{
    public const int Width = 1920, Height = 1080;
    private const double Before = 2.0, After = 1.4, Length = Before + After;

    public static async Task<int> RenderAsync(Clip clip, CarShot shot, int rows, int columns, double rate, string output, int threads, CancellationToken ct)
    {
        // The shot stays inside the time in which the car was tracked, and inside the recording.
        double first = shot.Places[0].At / rate, last = shot.Places[^1].At / rate;
        var start = Math.Max(shot.Peak - Before, first - 0.2);
        if (start + Length > last + 0.6) start = Math.Max(first - 0.2, last + 0.6 - Length);
        start = Math.Max(0, Math.Min(start, clip.Duration - Length));
        var count = (int)Math.Round(Length * clip.Rate);

        double[] Track(Func<Place, double> of) => [.. Enumerable.Range(0, count).Select(i => Between(shot.Places, (start + i / clip.Rate) * rate, of))];
        var x = Track(p => p.X);
        var wide = Track(p => p.Right - p.Left + 1);
        var middle = Track(p => (p.Top + p.Bottom) / 2.0);

        var seconds = Clip.N(count / clip.Rate);
        string[] sound = clip.HasSound
            ? ["-ss", Clip.N(start), "-t", seconds, .. Processor.SafeInput, "-i", clip.File, "-map", "0:v", "-map", "1:a:0",
               "-af", $"afade=t=in:d=0.12,afade=t=out:st={Clip.N(count / clip.Rate - 0.12)}:d=0.12", "-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2"]
            : ["-map", "0:v"];
        await using var writer = new FrameWriter(Width, Height, clip.RateText, [.. sound, .. Encode(16, threads), output]);
        var frame = new byte[Width * Height * 3];
        await foreach (var _ in clip.Is360 ? From360(clip, start, x, wide, middle, rows, columns, frame, threads, ct) : FromFlat(clip, start, x, wide, middle, rows, columns, frame, threads, ct))
            await writer.WriteAsync(frame, ct);
        if (writer.Count < clip.Rate / 2) throw new InvalidOperationException("The recording ends before this shot.");
        await writer.FinishAsync(ct);
        return writer.Count;
    }

    public static string[] Encode(int quality, int threads) =>
        ["-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", $"{quality}", "-threads", $"{threads}",
         "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-movflags", "+faststart"];

    private static double Between(List<Place> places, double at, Func<Place, double> of)
    {
        if (at <= places[0].At) return of(places[0]);
        for (var i = 1; i < places.Count; i++)
            if (at <= places[i].At) return of(places[i - 1]) + (of(places[i]) - of(places[i - 1])) * (at - places[i - 1].At) / (places[i].At - places[i - 1].At);
        return of(places[^1]);
    }

    /// <summary>A moving average over this many frames of a 30 fps video, or as long at another rate.</summary>
    internal static double[] Smooth(double[] values, int frames, double rate)
    {
        var reach = (int)Math.Round(frames * rate / 30 / 2 - 0.25);
        return [.. values.Select((_, i) => Enumerable.Range(i - reach, 2 * reach + 1).Average(k => values[Math.Clamp(k, 0, values.Length - 1)]))];
    }

    /// <summary>From a normal video: a crop that moves along with the car.</summary>
    private static async IAsyncEnumerable<int> FromFlat(Clip clip, double start, double[] x, double[] wide, double[] middle, int rows, int columns, byte[] frame, int threads,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        double sw = clip.Width, sh = clip.Height, most = Math.Min(sw, sh * Width / Height);
        var width = Smooth([.. wide.Select(w => w / columns * sw * 1.9)], 21, clip.Rate).Select(w => Math.Clamp(w, most / 2.4, most)).ToArray();
        var across = Smooth([.. x.Select(v => v / columns * sw)], 9, clip.Rate);
        var down = Smooth([.. middle.Select((v, i) => v / rows * sh - 0.08 * width[i] * Height / Width)], 15, clip.Rate);

        await using var reader = new FrameReader(["-ss", Clip.N(start), .. Processor.SafeInput, "-i", clip.File, "-map", "0:V:0",
            "-vf", $"{clip.Colours}fps={clip.RateText}", "-frames:v", $"{x.Length}", "-pix_fmt", "rgb24"]);
        var full = new byte[clip.Width * clip.Height * 3];
        for (var i = 0; i < x.Length && await reader.NextAsync(full, ct); i++)
        {
            double w = width[i], h = w * Height / Width;
            double left = Math.Clamp(across[i], w / 2, sw - w / 2) - w / 2, top = Math.Clamp(down[i], h / 2, sh - h / 2) - h / 2;
            Picture.Resize(full, clip.Width, clip.Height, left, top, left + w, top + h, frame, Width, Height, sharp: true, threads);
            yield return i;
        }
    }

    /// <summary>From a 360 video: a camera in the middle that turns with the car.</summary>
    private static async IAsyncEnumerable<int> From360(Clip clip, double start, double[] x, double[] wide, double[] middle, int rows, int columns, byte[] frame, int threads,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        int sw = clip.Width, sh = clip.Height;
        var yaw = Smooth([.. x.Select(v => (v / columns - 0.5) * 360)], 9, clip.Rate);
        var pitch = Smooth([.. middle.Select(v => (0.5 - v / rows) * 180 * 0.8)], 15, clip.Rate).Select(v => Math.Clamp(v, -40, -3)).ToArray();
        var zoom = Smooth([.. wide.Select(v => v * 360 / columns * 1.7)], 21, clip.Rate).Select(v => Math.Clamp(v, 62, 110)).ToArray();

        // Only the part of the picture that this shot needs is read, turned so that it does not cross the edge.
        var centre = Math.Atan2(yaw.Average(a => Math.Sin(a * Math.PI / 180)), yaw.Average(a => Math.Cos(a * Math.PI / 180))) * 180 / Math.PI;
        double side = 0, up = -90, low = 90;
        for (var i = 0; i < x.Length; i += 3)
        {
            var view = new View(yaw[i], pitch[i], zoom[i]);
            for (var k = 0; k <= 32; k++)
                foreach (var (u, v) in ((double, double)[])[(Width * (k / 32.0 - 0.5), -Height / 2.0), (Width * (k / 32.0 - 0.5), Height / 2.0), (-Width / 2.0, Height * (k / 32.0 - 0.5)), (Width / 2.0, Height * (k / 32.0 - 0.5))])
                {
                    var (lon, lat) = view.At((float)u, (float)v);
                    side = Math.Max(side, Math.Abs(Wrap(lon - centre)));
                    (up, low) = (Math.Max(up, lat), Math.Min(low, lat));
                }
        }
        var span = Math.Min(359, side * 2 + 4);
        int x0 = Even(Math.Max(0, (0.5 - span / 720) * sw)), x1 = Even(Math.Min(sw, (0.5 + span / 720) * sw + 1));
        int y0 = Even(Math.Max(0, (0.5 - Math.Min(90, up + 2) / 180) * sh)), y1 = Even(Math.Min(sh, (0.5 - Math.Max(-90, low - 2) / 180) * sh + 1));
        int cw = x1 - x0, ch = y1 - y0, turn = Even((centre / 360 + 1) % 1 * sw) % sw;
        var turned = turn * 360.0 / sw; // the turn is a whole number of pixels, so slightly off the centre
        var roll = turn == 0 ? "" : $"split[a][b];[a]crop={sw - turn}:{sh}:{turn}:0[a1];[b]crop={turn}:{sh}:0:0[b1];[a1][b1]hstack,";

        await using var reader = new FrameReader(["-ss", Clip.N(start), .. Processor.SafeInput, "-i", clip.File,
            "-filter_complex", $"[0:V:0]{clip.Colours}fps={clip.RateText},{roll}crop={cw}:{ch}:{x0}:{y0},format=rgb24[v]", "-map", "[v]", "-frames:v", $"{x.Length}"]);
        var part = new byte[cw * ch * 3];
        for (var i = 0; i < x.Length && await reader.NextAsync(part, ct); i++)
        {
            var view = new View(yaw[i], pitch[i], zoom[i]);
            Parallel.For(0, Height, new ParallelOptions { MaxDegreeOfParallelism = threads }, row =>
            {
                for (var column = 0; column < Width; column++)
                {
                    var (lon, lat) = view.At(column + 0.5f - Width / 2f, row + 0.5f - Height / 2f);
                    var px = (float)Math.Clamp((Wrap(lon - turned) / 360 + 0.5) * sw - x0, 0, cw - 1.001);
                    var py = (float)Math.Clamp((0.5 - lat / 180) * sh - y0, 0, ch - 1.001);
                    int ix = (int)px, iy = (int)py, a = (iy * cw + ix) * 3, b = a + cw * 3, o = (row * Width + column) * 3;
                    float fx = px - ix, fy = py - iy;
                    for (var c = 0; c < 3; c++)
                    {
                        float above = part[a + c] + (part[a + c + 3] - part[a + c]) * fx, below = part[b + c] + (part[b + c + 3] - part[b + c]) * fx;
                        frame[o + c] = (byte)(above + (below - above) * fy + 0.5f);
                    }
                }
            });
            yield return i;
        }
        static int Even(double v) => (int)v / 2 * 2;
    }

    private static double Wrap(double degrees) => ((degrees + 180) % 360 + 360) % 360 - 180;

    /// <summary>Which direction each pixel of the output looks in.</summary>
    private readonly struct View(double yaw, double pitch, double zoom)
    {
        private readonly float _f = (float)(Width / 2.0 / Math.Tan(zoom * Math.PI / 360));
        private readonly (float Sin, float Cos) _tilt = MathF.SinCos((float)(pitch * Math.PI / 180)), _turn = MathF.SinCos((float)(yaw * Math.PI / 180));

        public (float Lon, float Lat) At(float u, float v)
        {
            float x = u / _f, y = -v / _f;
            float up = y * _tilt.Cos + _tilt.Sin, ahead = _tilt.Cos - y * _tilt.Sin;
            float east = x * _turn.Cos + ahead * _turn.Sin, north = ahead * _turn.Cos - x * _turn.Sin;
            return (MathF.Atan2(east, north) * 180 / MathF.PI, MathF.Atan2(up, MathF.Sqrt(east * east + north * north)) * 180 / MathF.PI);
        }
    }
}
