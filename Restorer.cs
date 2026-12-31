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
/// <param name="Clarity">Opens dark areas, uses the full range from black to white, tames strong tints and adds local contrast, 0 to 1.</param>
/// <param name="FindStripes">Looks for a fine vertical stripe pattern and removes it when there is one.</param>
/// <param name="Steady">Evens out brightness that pulses, where it does.</param>
/// <param name="SoundNoiseReduction">Optional. Cleans the sound with this much hiss reduction in dB; without it the sound is copied.</param>
public sealed record Restoration(string Denoise, double Balance, double Lift = 0, double Saturation = 1,
    string? Crop = null, double? StripeFrequency = null, int? SoundNoiseReduction = null, double Clarity = 0, bool FindStripes = false, bool Steady = false);

/// <summary>Black and white point per colour, midtone bend per colour, and how far dark areas are opened up.</summary>
public sealed record Tone(double[] Low, double[] High, double[] Gamma, double Lift)
{
    public static readonly Tone None = new([0, 0, 0], [1, 1, 1], [1, 1, 1], 1);

    /// <summary>The largest difference between two corrections.</summary>
    public double Distance(Tone other)
    {
        static double Max(double[] a, double[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Max();
        return Math.Max(Math.Max(Max(Low, other.Low), Max(High, other.High)), Math.Max(Max(Gamma, other.Gamma), Math.Abs(Lift - other.Lift)));
    }
}

/// <summary>A run of frames [First, Last] that shares one colour correction.</summary>
public sealed record Scene(int First, int Last, Tone Tone, double Flatness);

public static class Restorer
{
    private const int W = 80, H = 60, Bins = 64;
    private const double MinSceneSeconds = 0.8;
    private const double MergeDistance = 0.08;
    private const double StripeThreshold = 2;
    private const int StripePictures = 5;
    private const int SampleStep = 13; // every 13th pixel is kept for the clearer-picture measurements
    private static readonly double[] Luma = [0.299, 0.587, 0.114];

    /// <summary>The filter steps that go before denoising.</summary>
    public static string GeometryFilters(Restoration r) => r.Crop is null ? "" : $"crop={r.Crop},";

    public static string RepairFilters(Restoration r) =>
        (r.StripeFrequency is { } f ? StripeFilter(f) + "," : "") + $"hqdn3d={r.Denoise}";

    /// <summary>
    /// Finds a stripe pattern: one spacing that stands far out from its neighbours in the fine detail of the picture's
    /// rows, and is the same in several pictures, as dark or busy scenes can hide it. Returns cycles per pixel, or null.
    /// </summary>
    public static double? FindStripes(string source, VideoInfo info, Restoration r, double? start, double? duration)
    {
        var (width, height) = r.Crop?.Split(':') is { } crop ? (int.Parse(crop[0]), int.Parse(crop[1])) : (info.Width, info.Height);
        const int pictures = 40, rowsPerPicture = 48;
        var step = (duration ?? info.Duration) / pictures;
        const double low = 0.2, high = 0.48;
        var count = (int)((high - low) * width * 2); // half a cycle over the width apart
        List<int> found = [];
        var window = Enumerable.Range(0, width).Select(x => 0.5 - 0.5 * Math.Cos(2 * Math.PI * x / (width - 1))).ToArray();
        for (var n = 0; n < pictures; n++)
        {
            var picture = Tool.RunBytes("ffmpeg", "-v", "error", "-ss", Inv($"{(start ?? 0) + (n + 0.5) * step:F3}"), "-i", source, "-map", "0:v:0",
                "-frames:v", "1", "-vf", $"{GeometryFilters(r)}format=gray", "-f", "rawvideo", "-");
            if (picture.Length < width * height) continue;
            var sums = new double[count];
            Parallel.For(0, count, k =>
            {
                var turn = 2 * Math.PI * (low + k / (2.0 * width));
                var (sin, cos) = (new double[width], new double[width]);
                for (var x = 0; x < width; x++) (sin[x], cos[x]) = (Math.Sin(turn * x) * window[x], Math.Cos(turn * x) * window[x]);
                for (var row = 0; row < rowsPerPicture; row++)
                {
                    var at = (int)((row + 0.5) * height / rowsPerPicture) * width;
                    double a = 0, b = 0;
                    for (var x = 0; x < width; x++) { a += picture[at + x] * cos[x]; b += picture[at + x] * sin[x]; }
                    sums[k] += a * a + b * b;
                }
            });
            var power = sums.Select(s => Math.Log(s + 1)).ToArray();
            var best = Array.IndexOf(power, power.Max());
            var near = Enumerable.Range(0, count).Where(k => Math.Abs(k - best) is > 6 and < 60).Select(k => power[k]).Order().ToArray();
            if (power[best] - near[near.Length / 2] > StripeThreshold) found.Add(best);
        }
        var agreed = found.Count == 0 ? [] : found.Select(f => found.Where(o => Math.Abs(o - f) <= 1).ToArray()).MaxBy(g => g.Length)!;
        if (agreed.Length < StripePictures)
        {
            Log.Write($"  no stripes found (at most {agreed.Length} of {pictures} pictures agree)");
            return null;
        }
        var frequency = low + agreed.Average() / (2.0 * width);
        Log.Write(Inv($"  stripes found in {agreed.Length} of {pictures} pictures, {frequency:F4} cycles per pixel"));
        return frequency;
    }

    public static string SoundFilter(int noiseReduction) =>
        $"adeclip,highpass=f=70,afftdn=nr={noiseReduction}:nf=-45:tn=1,loudnorm=I=-18:TP=-2:LRA=12,aresample=48000," +
        // The filters above delay the sound by a constant 25 ms (measured on four videos).
        "atrim=start=0.025,asetpts=PTS-STARTPTS";

    /// <summary>
    /// Finds the scenes and writes one colour table per scene. Each table bends only the midtones of
    /// red, green and blue, so black, white and burned-in subtitles stay as they are.
    /// </summary>
    public static string WriteSceneColours(string source, IEnumerable<string> seek, string rate, Restoration r, string steady, string work)
    {
        var frames = Measure(source, seek, rate, r, steady, work);
        var scenes = FindScenes(frames, ParseRate(rate), r);

        var filter = new StringBuilder(r.Clarity > 0 ? "format=gbrp10" : "format=gbrp") /* finer steps, as dark areas are stretched */;
        for (var i = 0; i < scenes.Count; i++)
        {
            var name = $"scene_{i:D4}.cube";
            File.WriteAllText(Path.Combine(work, name), Cube(scenes[i].Tone, r));
            filter.Append(Inv($",lut3d={name}:enable='between(n,{scenes[i].First},{(i == scenes.Count - 1 ? int.MaxValue : scenes[i].Last)})'"));
        }
        filter.Append(",scale=out_color_matrix=smpte170m:out_range=tv,format=yuv420p");
        if (r.Clarity > 0) filter.Append(Inv($",unsharp=13:13:{0.5 * r.Clarity:F2}:3:3:0")); // local contrast

        File.WriteAllLines(Path.Combine(work, "scenes.txt"), scenes.Select(s =>
            Inv($"{s.First / ParseRate(rate):F2}s frames {s.First}-{s.Last} gamma {s.Tone.Gamma[0]:F2} {s.Tone.Gamma[1]:F2} {s.Tone.Gamma[2]:F2} low {s.Tone.Low[0]:F2} {s.Tone.Low[1]:F2} {s.Tone.Low[2]:F2} high {s.Tone.High[0]:F2} {s.Tone.High[1]:F2} {s.Tone.High[2]:F2} lift {s.Tone.Lift:F2} flat {s.Flatness:F2}")));
        Log.Write($"  {scenes.Count} colour scenes in {frames.Count} frames");
        return filter.ToString();
    }

    private sealed record FrameStats(double[] LogSum, int Count, float[] Histogram, double Flatness, byte[] Sample);

    private static List<FrameStats> Measure(string source, IEnumerable<string> seek, string rate, Restoration r, string steady, string work)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = work };
        foreach (var a in (string[])["-v", "error", .. seek, "-map", "0:v:0", "-vf",
            $"fps={rate}:start_time=0,{GeometryFilters(r)}{steady}scale={W}:{H}:flags=area", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"])
            info.ArgumentList.Add(a);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start ffmpeg");
        using var stopping = Tool.Stop.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
        var error = process.StandardError.ReadToEndAsync();
        var stream = process.StandardOutput.BaseStream;
        var buffer = new byte[W * H * 3];
        var result = new List<FrameStats>();
        while (stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length)
            result.Add(Measure(buffer, r.Clarity > 0));
        process.WaitForExit();
        Tool.Stop.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException($"scene analysis failed: {error.Result.Trim()}");
        if (result.Count == 0) throw new InvalidOperationException("scene analysis found no frames");
        return result;
    }

    private static FrameStats Measure(byte[] pixels, bool keepSample)
    {
        var sum = new double[3];
        var histogram = new float[Bins];
        var count = 0;
        int same = 0, seen = 0;
        List<byte> sample = [];
        // Skip the edges, and the bottom where subtitles are.
        for (var y = H * 6 / 100; y < H * 88 / 100; y++)
            for (var x = W * 6 / 100; x < W * 94 / 100; x++)
            {
                var p = (y * W + x) * 3;
                if (keepSample && seen % SampleStep == 0) sample.AddRange(pixels.AsSpan(p, 3));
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
        return new FrameStats(sum, count, histogram, (double)same / seen, [.. sample]);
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
                scenes.Add(new Scene(first, last, Tone.None, flatness));
                continue;
            }
            var tone = Measure(frames, first, last, r) ?? scenes.LastOrDefault()?.Tone ?? Tone.None;

            // Join neighbours that need nearly the same correction, so a false cut causes no visible step.
            if (scenes.Count > 0 && scenes[^1].Tone != Tone.None && scenes[^1].Tone.Distance(tone) < MergeDistance)
            {
                var start = scenes[^1].First;
                scenes[^1] = new Scene(start, last, Measure(frames, start, last, r) ?? tone, flatness);
            }
            else scenes.Add(new Scene(first, last, tone, flatness));
        }
        return scenes;
    }

    /// <summary>Computer-made titles are exactly one colour over most of the picture; camera footage never is.</summary>
    private static bool IsTitleCard(List<FrameStats> frames, int first, int last, double flatness) =>
        flatness > 0.6 && frames[first..(last + 1)].Average(f => f.Count) > W * H / 10.0;

    private static Tone? Measure(List<FrameStats> frames, int first, int last, Restoration r) =>
        r.Clarity > 0 ? ClearTone(frames, first, last, r) : Gamma(frames, first, last, r) is { } gamma ? Tone.None with { Gamma = gamma } : null;

    /// <summary>How brightness is weighed. Faded film keeps most of its picture in red, so red counts for more there.</summary>
    private static double[] Weights(Restoration r)
    {
        var share = 0.5 * r.Clarity * r.Balance;
        double[] faded = [0.45, 0.40, 0.15];
        return [.. Luma.Select((l, c) => l * (1 - share) + faded[c] * share)];
    }

    private static Tone? ClearTone(List<FrameStats> frames, int first, int last, Restoration r)
    {
        // At most about 400 frames of a long scene are enough.
        List<double[]> pixels = [];
        for (var i = first; i <= last; i += 1 + (last - first) / 400)
            for (var p = 0; p < frames[i].Sample.Length; p += 3)
                pixels.Add([frames[i].Sample[p] / 255.0, frames[i].Sample[p + 1] / 255.0, frames[i].Sample[p + 2] / 255.0]);

        var weights = Weights(r);
        double Bright(double[] v) => v[0] * weights[0] + v[1] * weights[1] + v[2] * weights[2];
        static double Rank(double[] sorted, double share) => sorted[(int)((sorted.Length - 1) * share)];
        var all = pixels.Select(Bright).Order().ToArray();
        var each = Enumerable.Range(0, 3).Select(c => pixels.Select(v => v[c]).Order().ToArray()).ToArray();

        var low = each.Select(v => Math.Min((1 - r.Balance) * Rank(all, 0.01) + r.Balance * Rank(v, 0.01), 0.12) * r.Clarity * 0.85).ToArray();
        var high = each.Select(v => (1 - r.Balance) * Rank(all, 0.995) + r.Balance * Rank(v, 0.995)).ToArray();
        var top = high.Max() * 0.7;
        high = [.. high.Select(h => Math.Max(1 - (1 - Math.Max(h, top)) * r.Clarity, 0.5))];

        var mean = new double[3];
        List<double[]> used = [];
        foreach (var v in pixels)
        {
            double[] s = [.. v.Select((x, c) => Math.Clamp((x - low[c]) / (high[c] - low[c]), 0, 1))];
            if (Bright(s) <= 0.08 || s.Max() >= 0.97) continue; // no colour information
            used.Add(s);
            for (var c = 0; c < 3; c++) mean[c] += Math.Log(Math.Max(s[c], 0.02));
        }
        if (used.Count < pixels.Count / 20) return null; // almost black or white: nothing to measure

        for (var c = 0; c < 3; c++) mean[c] = Math.Min(mean[c] / used.Count, -0.02);
        var target = Bright(mean);
        double[] gamma = [.. mean.Select(m => Math.Clamp((m + (target - m) * r.Balance) * (1 - r.Lift) / m, 0.45, 2.4))];
        var middle = used.Select(s => Bright([.. s.Select((x, c) => Math.Pow(x, gamma[c]))])).Order().ElementAt(used.Count / 2);
        var lift = 1 - r.Clarity * (1 - Math.Clamp(Math.Log(0.40) / Math.Log(Math.Clamp(middle, 0.02, 0.98)), 0.62, 1));
        return new Tone(low, high, gamma, lift);
    }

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

    private static string Cube(Tone tone, Restoration r)
    {
        if (r.Clarity > 0 && tone != Tone.None) return ClearCube(tone, r);
        var (gamma, saturation) = (tone.Gamma, r.Saturation);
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

    private static string ClearCube(Tone tone, Restoration r)
    {
        const int size = 33;
        var weights = Weights(r);
        var text = new StringBuilder($"LUT_3D_SIZE {size}\n");
        for (var b = 0; b < size; b++)
            for (var g = 0; g < size; g++)
                for (var red = 0; red < size; red++)
                {
                    double[] v = [red / (size - 1.0), g / (size - 1.0), b / (size - 1.0)];
                    var spread = v.Max() - v.Min();
                    for (var c = 0; c < 3; c++) v[c] = Math.Pow(Math.Clamp((v[c] - tone.Low[c]) / (tone.High[c] - tone.Low[c]), 0, 1), tone.Gamma[c]);
                    var before = v[0] * weights[0] + v[1] * weights[1] + v[2] * weights[2];

                    // Opens the dark parts but keeps black black, then puts a little contrast back.
                    var light = before + (Math.Pow(before, tone.Lift) - before) * Smooth(before, 0, 0.22);
                    light += 0.12 * r.Clarity * (Smooth(light, 0, 1) - light);

                    // Strong tints fall back more than weak ones, and dark areas that are nearly grey become grey.
                    var tint = v.Max(x => Math.Abs(x - before));
                    var s = Math.Min((light + 0.03) / (before + 0.03), 1.5) * r.Saturation * (1 + 0.1 * r.Clarity) / (1 + 2.6 * r.Clarity * r.Balance * tint);
                    s *= Math.Max(1 - r.Clarity * (1 - Smooth(before, 0, 0.30)), 0.9 * Smooth(spread, 0.08, 0.28));
                    text.Append(Inv($"{Mix(v[0]):F5} {Mix(v[1]):F5} {Mix(v[2]):F5}\n"));

                    double Mix(double value) => Math.Clamp(light + (value - before) * s, 0, 1);
                }
        return text.ToString();

        static double Smooth(double x, double from, double to)
        {
            var t = Math.Clamp((x - from) / (to - from), 0, 1);
            return t * t * (3 - 2 * t);
        }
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

    public static double ParseRate(string rate)
    {
        var parts = rate.Split('/');
        return double.Parse(parts[0]) / (parts.Length > 1 ? double.Parse(parts[1]) : 1);
    }

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
