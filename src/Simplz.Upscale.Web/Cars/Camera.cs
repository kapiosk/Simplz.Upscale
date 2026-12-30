namespace Simplz.Upscale.Web.Cars;

/// <summary>
/// Where the camera looks in every frame: the middle and how much is in view, in blocks. It moves like a heavy camera on a tripod.
/// The car is measured only five times a second and not exactly, so following it closely would look shaky.
/// </summary>
public sealed record Camera(double[] X, double[] Y, double[] View)
{
    /// <param name="at">The frame of each measurement. Those from just outside the shot help too.</param>
    /// <param name="room">How many times wider than the car the view is.</param>
    /// <param name="edge">The width of the picture, when the view has to stay inside it.</param>
    public static Camera Plan(List<double> at, List<double> x, List<double> wide, List<double> middle, int frames, double rate, double room, double least, double most, double? edge)
    {
        var view = Array.ConvertAll(Smooth(at, [.. wide.Select(w => Math.Clamp(w * room, least, most))], frames, rate, _ => 0.45, 3), v => Math.Clamp(v, least, most));
        double ViewAt(double frame) => view[Math.Clamp((int)frame, 0, frames - 1)];
        // Limited before smoothing, so that the camera slows down towards the edge instead of hitting it.
        double Inside(double value, double wide) => edge is { } e ? Math.Clamp(value, wide / 2, e - wide / 2) : value;
        // Bends the line a little before the edge, over a few percent of the picture.
        double Ease(double value, double wide)
        {
            if (edge is not { } e) return value;
            var bend = 0.04 * wide;
            double Above(double v) => v > 20 * bend ? v : bend * Math.Log(1 + Math.Exp(v / bend));
            value = wide / 2 + Above(value - wide / 2);
            return e - wide / 2 - Above(e - wide / 2 - value);
        }
        double[] target = [.. x.Select((v, i) => Inside(v, ViewAt(at[i])))];

        // Calm as long as the car is, and quicker while it rushes past.
        var first = Smooth(at, target, frames, rate, _ => 0.9, 0.7);
        var speed = first.Select((_, i) => Math.Abs(first[Math.Min(i + 1, frames - 1)] - first[Math.Max(i - 1, 0)]) / 2 * rate / view[i]).ToArray();
        var reach = (int)Math.Round(0.4 * rate);
        double Speed(int i) => Enumerable.Range(i - reach, 2 * reach + 1).Average(k => speed[Math.Clamp(k, 0, frames - 1)]);
        var across = Smooth(at, target, frames, rate, i => Math.Min(0.4 + 0.4 * Speed(i), 1.2), 0.7);
        return new Camera([.. across.Select((v, i) => Inside(Ease(v, view[i]), view[i]))], Smooth(at, middle, frames, rate, _ => 0.4, 0.7), view);
    }

    /// <summary>
    /// The smoothest line near the measurements: it weighs their distance against changes in acceleration.
    /// Movement faster than <paramref name="hertz"/> is left out, and measurements far off, by more than about <paramref name="noise"/>, count less.
    /// </summary>
    internal static double[] Smooth(List<double> at, IReadOnlyList<double> values, int frames, double rate, Func<int, double> hertz, double noise)
    {
        int before = (int)Math.Ceiling(Math.Max(0, -at[0])), n = Math.Max(before + frames, before + (int)Math.Ceiling(at[^1]) + 1);
        var density = (double)at.Count / n;
        var calm = new double[n, 4]; // the lower half of a symmetric matrix with three side bands
        double[] step = [-1, 3, -3, 1];
        for (var i = 0; i + 3 < n; i++)
        {
            var weight = density / Math.Pow(2 * Math.PI * hertz(Math.Clamp(i + 1 - before, 0, frames - 1)) / rate, 6);
            for (var a = 0; a < 4; a++) for (var b = 0; b <= a; b++) calm[i + a, a - b] += weight * step[a] * step[b];
        }
        var weights = Enumerable.Repeat(1.0, at.Count).ToArray();
        var line = new double[n];
        for (var round = 0; round < 5; round++)
        {
            var sum = (double[,])calm.Clone();
            var right = new double[n];
            for (var k = 0; k < at.Count; k++)
            {
                var i = Math.Clamp((int)Math.Floor(at[k] + before), 0, n - 2);
                double late = Math.Clamp(at[k] + before - i, 0, 1), early = 1 - late, w = weights[k];
                sum[i, 0] += w * early * early; sum[i + 1, 0] += w * late * late; sum[i + 1, 1] += w * early * late;
                right[i] += w * early * values[k]; right[i + 1] += w * late * values[k];
            }
            line = Solve(sum, right);
            double[] off = [.. at.Select((t, k) =>
            {
                var i = Math.Clamp((int)Math.Floor(t + before), 0, n - 2);
                var late = Math.Clamp(t + before - i, 0, 1);
                return Math.Abs(values[k] - line[i] * (1 - late) - line[i + 1] * late);
            })];
            var usual = Math.Max(1.4826 * off.Order().ElementAt(off.Length / 2), noise);
            weights = [.. off.Select(o => 1 / Math.Max(1, o / (2 * usual)))];
        }
        return line[before..(before + frames)];
    }

    /// <summary>Cholesky for a matrix with three side bands. Overwrites both.</summary>
    private static double[] Solve(double[,] m, double[] v)
    {
        var n = v.Length;
        for (var i = 0; i < n; i++)
        {
            for (var d = Math.Min(3, i); d >= 0; d--)
            {
                var j = i - d;
                var sum = m[i, d];
                for (var k = Math.Max(0, i - 3); k < j; k++) sum -= m[i, i - k] * m[j, j - k];
                m[i, d] = d == 0 ? Math.Sqrt(sum) : sum / m[j, 0];
            }
            for (var d = 1; d <= Math.Min(3, i); d++) v[i] -= m[i, d] * v[i - d];
            v[i] /= m[i, 0];
        }
        for (var i = n - 1; i >= 0; i--)
        {
            for (var d = 1; d <= 3 && i + d < n; d++) v[i] -= m[i + d, d] * v[i + d];
            v[i] /= m[i, 0];
        }
        return v;
    }
}
