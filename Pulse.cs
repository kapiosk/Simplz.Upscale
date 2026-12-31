using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Simplz.Upscale;

/// <summary>
/// Evens out brightness that pulses, as on tapes whose player or camera kept readjusting itself. Each picture is
/// moved to the average brightness and contrast of the second or so around it. Only stretches that swing up and down
/// again and again are touched, and never across a cut, so a lamp that is switched on still looks that way.
/// </summary>
public static class Pulse
{
    private const int W = 96, H = 72;
    private const int Black = 18; // at or below this a picture is crushed, and its true brightness unknown
    private const double Swing = 6; // brightness steps, of 255, that count as a swing
    private const double Around = 0.5; // seconds, the width of the average
    private const double SameShot = 0.6; // how alike two neighbouring pictures are, whatever their brightness
    private static readonly double[] Shares = [0.05, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 0.95];

    /// <summary>Writes the correction for each picture and returns the filter that applies it, or "" when nothing pulses.</summary>
    public static string WriteSteps(string source, IEnumerable<string> seek, string rate, double fps, string geometry, string work)
    {
        var (levels, starts) = Measure(source, seek, rate, geometry);
        var text = new StringBuilder();
        var (corrected, wasNeutral) = (0, true);
        for (var s = 0; s < starts.Count; s++)
        {
            var shot = levels[starts[s]..(s + 1 < starts.Count ? starts[s + 1] : levels.Count)];
            var weights = Weights([.. shot.Select(l => l.Average())], fps);
            var targets = Enumerable.Range(0, Shares.Length).Select(k => Smooth([.. shot.Select(l => l[k])], Around * fps)).ToArray();
            for (var i = 0; i < shot.Count; i++)
            {
                var (gain, shift) = Fit(shot[i], [.. targets.Select(t => t[i])], weights[i]);
                var neutral = weights[i] < 0.02;
                if (!neutral) corrected++;
                if (neutral && wasNeutral) continue;
                // The filter turns v into gain * (v - 0.5) + 0.5 + brightness, with v from 0 to 1.
                var brightness = neutral ? 0 : shift / 255 + 0.5 * gain - 0.5;
                text.Append(Inv($"{Math.Max(0, starts[s] + i - 0.5) / fps:F4} eq contrast {(neutral ? 1 : gain):F4}, eq brightness {brightness:F4};\n"));
                wasNeutral = neutral;
            }
        }
        Log.Write(Inv($"  brightness evened out in {corrected} of {levels.Count} frames"));
        if (corrected == 0) return "";
        File.WriteAllText(Path.Combine(work, "pulse.txt"), text.ToString());
        return "sendcmd=f=pulse.txt,eq=contrast=1,";
    }

    private static (List<double[]> Levels, List<int> Starts) Measure(string source, IEnumerable<string> seek, string rate, string geometry)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in (string[])["-v", "error", .. seek, "-map", "0:v:0", "-vf",
            $"fps={rate}:start_time=0,{geometry}format=yuv420p,extractplanes=y,scale={W}:{H}:flags=area", "-f", "rawvideo", "-pix_fmt", "gray", "-"])
            info.ArgumentList.Add(a);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start ffmpeg");
        using var stopping = Tool.Stop.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
        var error = process.StandardError.ReadToEndAsync();
        var (picture, before) = (new byte[W * H], new byte[W * H]);
        List<double[]> levels = [];
        List<int> starts = [0];
        while (process.StandardOutput.BaseStream.ReadAtLeast(picture, picture.Length, throwOnEndOfStream: false) == picture.Length)
        {
            if (levels.Count > 0 && Alike(picture, before) < SameShot) starts.Add(levels.Count);
            levels.Add(Levels(picture));
            (picture, before) = (before, picture);
        }
        process.WaitForExit();
        Tool.Stop.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException($"brightness analysis failed: {error.Result.Trim()}");
        if (levels.Count == 0) throw new InvalidOperationException("brightness analysis found no frames");
        return (levels, starts);
    }

    /// <summary>The brightness that each share of the picture stays below.</summary>
    private static double[] Levels(byte[] picture)
    {
        var counts = new int[256];
        foreach (var v in picture) counts[v]++;
        var result = new double[Shares.Length];
        for (int k = 0, v = 0, below = 0; k < Shares.Length; k++)
        {
            var wanted = Shares[k] * picture.Length;
            while (below + counts[v] < wanted) below += counts[v++];
            result[k] = v - 0.5 + (wanted - below) / counts[v];
        }
        return result;
    }

    /// <summary>Correlation of two pictures: 1 for the same shapes, whatever the brightness and contrast.</summary>
    private static double Alike(byte[] a, byte[] b)
    {
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        for (var i = 0; i < a.Length; i++) { sa += a[i]; sb += b[i]; saa += a[i] * a[i]; sbb += b[i] * b[i]; sab += a[i] * b[i]; }
        var (va, vb) = (saa - sa * sa / a.Length, sbb - sb * sb / a.Length);
        return va < a.Length || vb < a.Length ? 1 : (sab - sa * sb / a.Length) / Math.Sqrt(va * vb); // an empty picture says nothing
    }

    /// <summary>1 where the brightness swings at least four times within three seconds, 0 where it does so at most twice.</summary>
    private static double[] Weights(double[] brightness, double fps)
    {
        List<int> turns = [];
        var (low, high, rising) = (0, 0, (bool?)null);
        for (var i = 1; i < brightness.Length; i++)
        {
            if (brightness[i] < brightness[low]) low = i;
            if (brightness[i] > brightness[high]) high = i;
            if (rising != true && brightness[i] - brightness[low] > Swing) { if (rising is false) turns.Add(low); (rising, high) = (true, i); }
            else if (rising != false && brightness[high] - brightness[i] > Swing) { if (rising is true) turns.Add(high); (rising, low) = (false, i); }
        }
        var reach = (int)(1.5 * fps);
        var weights = brightness.Select((_, i) =>
        {
            // Near the ends of a shot the same three seconds are moved inwards.
            var from = Math.Clamp(i - reach, 0, Math.Max(0, brightness.Length - 1 - 2 * reach));
            return Math.Clamp((turns.Count(t => t >= from && t <= from + 2 * reach) - 2) / 2.0, 0, 1);
        }).ToArray();
        return turns.Count < 3 ? weights : Smooth(weights, 0.3 * fps);
    }

    private static double[] Smooth(double[] values, double sigma)
    {
        var reach = (int)(3 * sigma);
        var bell = Enumerable.Range(-reach, 2 * reach + 1).Select(d => Math.Exp(-0.5 * d * d / (sigma * sigma))).ToArray();
        var result = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            double sum = 0, total = 0;
            for (var d = Math.Max(-reach, -i); d <= reach && i + d < values.Length; d++) (sum, total) = (sum + bell[d + reach] * values[i + d], total + bell[d + reach]);
            result[i] = sum / total;
        }
        return result;
    }

    /// <summary>The straight line that brings the levels of a picture closest to the wanted ones.</summary>
    private static (double Gain, double Shift) Fit(double[] have, double[] want, double weight)
    {
        var used = Enumerable.Range(0, have.Length).Where(k => have[k] > Black).ToArray();
        if (used.Length < 3) used = [.. Enumerable.Range(have.Length - 3, 3)];
        double mx = used.Average(k => have[k]), my = used.Average(k => want[k]);
        double xx = used.Sum(k => (have[k] - mx) * (have[k] - mx)), xy = used.Sum(k => (have[k] - mx) * (want[k] - my));
        const double steady = 40; // keeps the contrast of flat pictures as it is
        var gain = 1 + weight * (Math.Clamp((xy + steady) / (xx + steady), 0.6, 2) - 1);
        return (gain, mx + weight * (my - mx) - gain * mx);
    }

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
