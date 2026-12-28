using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Simplz.Upscale;

/// <summary>Per-video repair settings, applied before the AI pass.</summary>
/// <param name="Denoise">FFmpeg hqdn3d strengths (luma and colour, space and time).</param>
/// <param name="Balance">How far to pull each scene's midtones towards neutral, 0 to 1.</param>
/// <param name="Lift">How much to brighten midtones, 0 to 1.</param>
/// <param name="Saturation">1 keeps the colour strength.</param>
/// <param name="Crop">Optional width:height:x:y that removes damaged edges.</param>
/// <param name="StripeFrequency">Optional. Cycles per pixel of a vertical stripe pattern to remove.</param>
/// <param name="SoundNoiseReduction">Optional. Cleans the sound with this much hiss reduction in dB; without it the sound is copied.</param>
public sealed record Restoration(string Denoise, double Balance, double Lift = 0, double Saturation = 1,
    string? Crop = null, double? StripeFrequency = null, int? SoundNoiseReduction = null);

/// <summary>A run of frames [First, Last] that shares one colour correction.</summary>
public sealed record Scene(int First, int Last, double[] Gamma, double Flatness);

public static class Restorer
{
    private const int W = 80, H = 60, Bins = 64;
    private const double MinSceneSeconds = 0.8;
    private const double MergeDistance = 0.08;
    private static readonly double[] Luma = [0.299, 0.587, 0.114];

    /// <summary>The filter steps that go before denoising.</summary>
    public static string GeometryFilters(Restoration r) => r.Crop is null ? "" : $"crop={r.Crop},";

    public static string RepairFilters(Restoration r) =>
        (r.StripeFrequency is { } f ? StripeFilter(f) + "," : "") + $"hqdn3d={r.Denoise}";

    public static string SoundFilter(int noiseReduction) =>
        $"adeclip,highpass=f=70,afftdn=nr={noiseReduction}:nf=-45:tn=1,loudnorm=I=-18:TP=-2:LRA=12,aresample=48000," +
        // The filters above delay the sound by a constant 25 ms (measured on four videos).
        "atrim=start=0.025,asetpts=PTS-STARTPTS";

    /// <summary>
    /// Finds the scenes and writes one colour table per scene. Each table bends only the midtones of
    /// red, green and blue, so black, white and burned-in subtitles stay as they are.
    /// </summary>
    public static string WriteSceneColours(string source, IEnumerable<string> seek, string rate, Restoration r, string work)
    {
        var frames = Measure(source, seek, rate, r);
        var scenes = FindScenes(frames, ParseRate(rate), r);

        var filter = new StringBuilder("format=gbrp");
        for (var i = 0; i < scenes.Count; i++)
        {
            var name = $"scene_{i:D4}.cube";
            File.WriteAllText(Path.Combine(work, name), Cube(scenes[i].Gamma, r.Saturation));
            filter.Append(Inv($",lut3d={name}:enable='between(n,{scenes[i].First},{(i == scenes.Count - 1 ? int.MaxValue : scenes[i].Last)})'"));
        }
        filter.Append(",scale=out_color_matrix=smpte170m:out_range=tv,format=yuv420p");

        File.WriteAllLines(Path.Combine(work, "scenes.txt"), scenes.Select(s =>
            Inv($"{s.First / ParseRate(rate):F2}s frames {s.First}-{s.Last} gamma {s.Gamma[0]:F2} {s.Gamma[1]:F2} {s.Gamma[2]:F2} flat {s.Flatness:F2}")));
        Log.Write($"  {scenes.Count} colour scenes in {frames.Count} frames");
        return filter.ToString();
    }

    private sealed record FrameStats(double[] LogSum, int Count, float[] Histogram, double Flatness);

    private static List<FrameStats> Measure(string source, IEnumerable<string> seek, string rate, Restoration r)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in (string[])["-v", "error", .. seek, "-map", "0:v:0", "-vf",
            $"fps={rate}:start_time=0,{GeometryFilters(r)}scale={W}:{H}:flags=area", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"])
            info.ArgumentList.Add(a);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start ffmpeg");
        using var stopping = Tool.Stop.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
        var error = process.StandardError.ReadToEndAsync();
        var stream = process.StandardOutput.BaseStream;
        var buffer = new byte[W * H * 3];
        var result = new List<FrameStats>();
        while (stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length)
            result.Add(Measure(buffer));
        process.WaitForExit();
        Tool.Stop.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException($"scene analysis failed: {error.Result.Trim()}");
        if (result.Count == 0) throw new InvalidOperationException("scene analysis found no frames");
        return result;
    }

    private static FrameStats Measure(byte[] pixels)
    {
        var sum = new double[3];
        var histogram = new float[Bins];
        var count = 0;
        int same = 0, seen = 0;
        // Skip the edges, and the bottom where subtitles are.
        for (var y = H * 6 / 100; y < H * 88 / 100; y++)
            for (var x = W * 6 / 100; x < W * 94 / 100; x++)
            {
                var p = (y * W + x) * 3;
                seen++;
                if (pixels[p] == pixels[p - 3] && pixels[p + 1] == pixels[p - 2] && pixels[p + 2] == pixels[p - 1]) same++;
                histogram[(pixels[p] >> 6) << 4 | (pixels[p + 1] >> 6) << 2 | pixels[p + 2] >> 6]++;
                double red = pixels[p] / 255.0, green = pixels[p + 1] / 255.0, blue = pixels[p + 2] / 255.0;
                var luma = red * Luma[0] + green * Luma[1] + blue * Luma[2];
                if (luma <= 0.06 || Math.Max(red, Math.Max(green, blue)) >= 0.97) continue; // no colour information
                sum[0] += Math.Log(Math.Max(red, 0.02));
                sum[1] += Math.Log(Math.Max(green, 0.02));
                sum[2] += Math.Log(Math.Max(blue, 0.02));
                count++;
            }
        var total = histogram.Sum();
        for (var i = 0; i < Bins; i++) histogram[i] /= total;
        return new FrameStats(sum, count, histogram, (double)same / seen);
    }

    private static List<Scene> FindScenes(List<FrameStats> frames, double fps, Restoration r)
    {
        var change = new double[frames.Count];
        for (var i = 1; i < frames.Count; i++)
            for (var b = 0; b < Bins; b++) change[i] += Math.Abs(frames[i].Histogram[b] - frames[i - 1].Histogram[b]);

        // A cut is a sudden jump that also stands out from the movement around it.
        List<int> starts = [0];
        for (var i = 1; i < frames.Count; i++)
        {
            var near = change[Math.Max(1, i - 6)..Math.Min(change.Length, i + 7)].Order().ToArray();
            if (change[i] > 0.4 && change[i] > 4 * near[near.Length / 2] && i - starts[^1] >= MinSceneSeconds * fps) starts.Add(i);
        }

        List<Scene> scenes = [];
        for (var s = 0; s < starts.Count; s++)
        {
            var first = starts[s];
            var last = (s + 1 < starts.Count ? starts[s + 1] : frames.Count) - 1;
            var flatness = frames[first..(last + 1)].Average(f => f.Flatness);
            if (IsTitleCard(frames, first, last, flatness))
            {
                scenes.Add(new Scene(first, last, [1, 1, 1], flatness));
                continue;
            }
            var gamma = Gamma(frames, first, last, r) ?? scenes.LastOrDefault()?.Gamma ?? [1, 1, 1];

            // Join neighbours that need nearly the same correction, so a false cut causes no visible step.
            if (scenes.Count > 0 && !scenes[^1].Gamma.All(g => g == 1) && scenes[^1].Gamma.Zip(gamma, (a, b) => Math.Abs(a - b)).Max() < MergeDistance)
            {
                var start = scenes[^1].First;
                scenes[^1] = new Scene(start, last, Gamma(frames, start, last, r) ?? gamma, flatness);
            }
            else scenes.Add(new Scene(first, last, gamma, flatness));
        }
        return scenes;
    }

    /// <summary>Computer-made titles are exactly one colour over most of the picture; camera footage never is.</summary>
    private static bool IsTitleCard(List<FrameStats> frames, int first, int last, double flatness) =>
        flatness > 0.6 && frames[first..(last + 1)].Average(f => f.Count) > W * H / 10.0;

    private static double[]? Gamma(List<FrameStats> frames, int first, int last, Restoration r)
    {
        var mean = new double[3];
        long count = 0;
        for (var i = first; i <= last; i++)
        {
            count += frames[i].Count;
            for (var c = 0; c < 3; c++) mean[c] += frames[i].LogSum[c];
        }
        if (count < 200L * (last - first + 1) / 4) return null; // almost black or white: nothing to measure

        for (var c = 0; c < 3; c++) mean[c] = Math.Min(mean[c] / count, -0.02);
        var target = mean[0] * Luma[0] + mean[1] * Luma[1] + mean[2] * Luma[2];
        return [.. mean.Select(m => Math.Clamp((m + (target - m) * r.Balance) * (1 - r.Lift) / m, 0.45, 2.4))];
    }

    private static string Cube(double[] gamma, double saturation)
    {
        const int size = 33;
        var text = new StringBuilder($"LUT_3D_SIZE {size}\n");
        for (var b = 0; b < size; b++)
            for (var g = 0; g < size; g++)
                for (var red = 0; red < size; red++)
                {
                    double[] v = [red / (size - 1.0), g / (size - 1.0), b / (size - 1.0)];
                    var spread = v.Max() - v.Min();
                    for (var c = 0; c < 3; c++) v[c] = Math.Pow(Math.Max(v[c], 1e-5), gamma[c]);
                    var luma = v[0] * Luma[0] + v[1] * Luma[1] + v[2] * Luma[2];

                    // Dark areas turn neutral instead of tinted, unless they were truly colourful.
                    var s = saturation * Math.Clamp(0.35 + luma / 0.22 * 0.65, 0, 1);
                    if (spread > 0.25) s = Math.Max(s, saturation * 0.9);
                    text.Append(Inv($"{Mix(v[0]):F5} {Mix(v[1]):F5} {Mix(v[2]):F5}\n"));

                    double Mix(double value) => Math.Clamp(luma + (value - luma) * s, 0, 1);
                }
        return text.ToString();
    }

    /// <summary>A narrow horizontal notch: removes one stripe spacing from the brightness, keeps the rest.</summary>
    private static string StripeFilter(double frequency)
    {
        const int half = 24, scale = 10000; // FFmpeg reads whole numbers only
        var window = Enumerable.Range(-half, 2 * half + 1).Select(n => 0.5 + 0.5 * Math.Cos(Math.PI * n / (half + 1))).ToArray();
        var sum = window.Sum();
        var taps = window.Select((w, i) => (int)Math.Round(-2 * w / sum * Math.Cos(2 * Math.PI * frequency * (i - half)) * scale)).ToArray();
        taps[half] += scale;
        taps[half] += scale - taps.Sum(); // keep overall brightness exact
        const string keep = "0 0 0 0 1 0 0 0 0";
        return $"convolution=0m='{string.Join(' ', taps)}':0rdiv=0.0001:0mode=row:1m='{keep}':2m='{keep}'";
    }

    private static double ParseRate(string rate)
    {
        var parts = rate.Split('/');
        return double.Parse(parts[0]) / (parts.Length > 1 ? double.Parse(parts[1]) : 1);
    }

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
