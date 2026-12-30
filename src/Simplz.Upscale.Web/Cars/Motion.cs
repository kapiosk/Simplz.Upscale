using System.IO.Compression;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Cars;

/// <summary>Which blocks of the picture moved, five times a second.</summary>
public sealed class Motion(int rows, int columns, double rate, List<byte[]> samples)
{
    public const int Block = 4, Wide = 960, PerSecond = 5;
    private const int Threshold = 22;

    public int Rows => rows;
    public int Columns => columns;
    public double Rate => rate;
    public int Count => samples.Count;
    public bool this[int t, int row, int column] => samples[t][row * columns + column] != 0;

    /// <summary>Compares each sample with a running average of what was there before.</summary>
    public static async Task<Motion> ScanAsync(Clip clip, int threads, Func<double, Task> report, CancellationToken ct)
    {
        int w = Wide, h = Math.Max(Block, (int)Math.Round((double)Wide * clip.Height / clip.Width / Block) * Block), size = w * h;
        await using var reader = new FrameReader(["-threads", $"{threads}", .. Processor.SafeInput, "-i", clip.File, "-map", "0:V:0",
            "-vf", $"fps={PerSecond},scale={w}:{h}:flags=area,format=gray", "-pix_fmt", "gray"]);
        var frame = new byte[size];
        float[] soft = new float[size], usual = new float[size];
        var samples = new List<byte[]>();
        while (await reader.NextAsync(frame, ct))
        {
            double mean = 0, usualMean = 0;
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    int i = y * w + x, sum = frame[i];
                    if (y > 0 && y < h - 1 && x > 0 && x < w - 1)
                    {
                        sum = frame[i - w - 1] + frame[i - w] + frame[i - w + 1] + frame[i - 1] + frame[i] + frame[i + 1] + frame[i + w - 1] + frame[i + w] + frame[i + w + 1];
                        soft[i] = sum / 9f;
                    }
                    else soft[i] = sum;
                    mean += soft[i];
                    usualMean += usual[i];
                }
            if (samples.Count == 0) { soft.CopyTo(usual, 0); usualMean = mean; }
            var brighter = (float)((mean - usualMean) / size);
            var moved = new int[h / Block * (w / Block)];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var i = y * w + x;
                    var difference = soft[i] - brighter - usual[i];
                    var moves = Math.Abs(difference) > Threshold;
                    if (moves) moved[y / Block * (w / Block) + x / Block]++;
                    usual[i] += (moves ? 0.004f : 0.06f) * difference;
                }
            samples.Add([.. moved.Select(m => (byte)(m > Block * Block / 4 ? 1 : 0))]);
            await report(Math.Min(1, samples.Count / (clip.Duration * PerSecond)));
        }
        return samples.Count > 0 ? new Motion(h / Block, w / Block, PerSecond, samples) : throw new InvalidOperationException("No picture could be read from this video.");
    }

    public void Save(string file)
    {
        using var writer = new BinaryWriter(new GZipStream(File.Create(file), CompressionLevel.Optimal));
        writer.Write(rows); writer.Write(columns); writer.Write(rate); writer.Write(samples.Count);
        foreach (var sample in samples) writer.Write(sample);
    }

    public static Motion Load(Stream data)
    {
        using var reader = new BinaryReader(new GZipStream(data, CompressionMode.Decompress));
        int rows = reader.ReadInt32(), columns = reader.ReadInt32();
        var rate = reader.ReadDouble();
        var samples = new List<byte[]>();
        for (var left = reader.ReadInt32(); left > 0; left--) samples.Add(reader.ReadBytes(rows * columns));
        return new Motion(rows, columns, rate, samples);
    }

    /// <summary>How often each block moved, from 0 to 1.</summary>
    public double[] Heat()
    {
        var heat = new double[rows * columns];
        foreach (var sample in samples) for (var i = 0; i < heat.Length; i++) heat[i] += sample[i];
        for (var i = 0; i < heat.Length; i++) heat[i] /= samples.Count;
        return heat;
    }

    /// <summary>A first guess at the road: the band of rows where most of the movement is. A person should correct it.</summary>
    public Road GuessRoad()
    {
        var heat = Heat();
        var bands = Enumerable.Range(0, rows).Select(r => heat.AsSpan(r * columns, columns).ToArray().Sum()).ToArray();
        var busy = Enumerable.Range(0, rows).Where(r => bands[r] > 0.2 * bands.Max()).ToList();
        return busy.Count == 0 ? new Road(0, rows, 0, columns) : new Road(Math.Max(0, busy[0] - 2), Math.Min(rows, busy[^1] + 3), 0, columns);
    }

    /// <summary>Finds each passing car inside the road.</summary>
    public List<CarShot> FindCars(Road road, int minTravel, int maxJump)
    {
        int width = road.Right - road.Left, height = road.Bottom - road.Top;
        var counts = new int[Count, width];
        for (var t = 0; t < Count; t++)
            for (var c = 0; c < width; c++)
                for (var r = road.Top; r < road.Bottom; r++) if (this[t, r, road.Left + c]) counts[t, c]++;

        // Cars that meet look like one movement, in which only the larger is found. So look again at what the finds leave over.
        var shots = Look();
        for (var i = 0; i < 3; i++)
        {
            foreach (var place in shots.SelectMany(s => s.Places))
                for (var c = Math.Max(0, place.Left - road.Left - 2); c <= Math.Min(width - 1, place.Right - road.Left + 2); c++) counts[(int)place.At, c] = 0;
            var more = Look().Where(s => !shots.Any(before => GoesOn(before.Places, s.Places))).ToList();
            if (more.Count == 0) break;
            shots.AddRange(more);
        }
        return [.. shots.OrderBy(s => s.Peak)];

        // The part of a long pass that lies outside a track found before is not another car. One that drives the other way is.
        bool GoesOn(List<Place> a, List<Place> b) => (a[^1].X > a[0].X) == (b[^1].X > b[0].X) && (Meet(a[^1], b[0]) || Meet(b[^1], a[0]));
        bool Meet(Place end, Place next) => Math.Abs(next.At - end.At) <= 5 && Math.Abs(next.X - end.X) <= maxJump;

        List<CarShot> Look()
        {
            var shots = new List<CarShot>();
            foreach (var group in Groups(counts, Count, width))
            {
                if (group.Count < 15 || group.Max(g => g.C) - group.Min(g => g.C) < minTravel) continue;
                int t0 = group.Min(g => g.T), t1 = group.Max(g => g.T);
                var size = new double[t1 - t0 + 1];
                foreach (var (t, c) in group) size[t - t0] += counts[t, c];
                var smooth = size.Select((_, i) => ((i > 0 ? size[i - 1] : 0) + size[i] + (i + 1 < size.Length ? size[i + 1] : 0)) / 3).ToArray();

                var peaks = new List<int>();
                foreach (var j in Enumerable.Range(0, smooth.Length).OrderByDescending(j => smooth[j]))
                {
                    if (smooth[j] < 0.35 * smooth.Max()) break;
                    if (peaks.Any(p => Math.Abs(p - j) < 8)) continue;
                    if (j == 0 || j == smooth.Length - 1 || (smooth[j] >= smooth[j - 1] && smooth[j] >= smooth[j + 1])) peaks.Add(j);
                }
                var mine = new List<CarShot>();
                foreach (var peak in peaks.Select(j => t0 + j)) // largest first
                {
                    if (BlobAt(peak, null) is not { } big) continue;
                    var places = new List<Place> { big };
                    foreach (var way in (int[])[-1, 1])
                    {
                        var near = big.X;
                        var missed = 0;
                        for (var t = peak + way; missed < 4 && Math.Abs(t - peak) <= 20 && t >= 0 && t < Count; t += way)
                        {
                            if (BlobAt(t, near) is { } next) { places.Add(next); near = next.X; missed = 0; }
                            else missed++;
                        }
                    }
                    // A car that hardly changes in size has several peaks; its track is then the same one.
                    if (mine.Any(m => SameCar(m.Places, places))) continue;
                    mine.Add(new CarShot { Peak = peak / rate, Places = [.. places.OrderBy(p => p.At)] });
                }
                shots.AddRange(mine.OrderBy(m => m.Peak));
            }
            return shots;
        }

        static bool SameCar(List<Place> a, List<Place> b)
        {
            var both = a.Join(b, p => p.At, q => q.At, (p, q) => p == q).ToList();
            // Two cars close behind each other share a part of their tracks, so most of the track has to be the same.
            return both.Count > 0.7 * Math.Min(a.Count, b.Count) && both.Count(same => same) > 0.8 * both.Count;
        }

        Place? BlobAt(int t, double? near)
        {
            Place? best = null;
            var bestKey = double.MaxValue;
            for (int c = 0, start = -1, last = -1; c <= width; c++)
            {
                var active = c < width && counts[t, c] > 0;
                if (start >= 0 && (c == width || (active && c - last > 3)))
                {
                    int top = int.MaxValue, bottom = -1, total = 0;
                    for (var r = road.Top; r < road.Bottom; r++)
                        for (var k = start; k <= last; k++)
                            if (counts[t, k] > 0 && this[t, r, road.Left + k]) { top = Math.Min(top, r); bottom = Math.Max(bottom, r); total++; }
                    var x = (start + last) / 2.0 + road.Left;
                    var key = near is { } n ? Math.Abs(x - n) : -total;
                    if (key < bestKey) (bestKey, best) = (key, new Place(t, x, start + road.Left, last + road.Left, top, bottom));
                    start = -1;
                }
                if (!active) continue;
                if (start < 0) start = c;
                last = c;
            }
            return near is not null && bestKey > maxJump ? null : best;
        }
    }

    /// <summary>Movement that touches, at most two columns and two samples apart.</summary>
    private static List<List<(int T, int C)>> Groups(int[,] counts, int times, int width)
    {
        var seen = new bool[times, width];
        var groups = new List<List<(int, int)>>();
        for (var t = 0; t < times; t++)
            for (var c = 0; c < width; c++)
            {
                if (counts[t, c] == 0 || seen[t, c]) continue;
                var group = new List<(int T, int C)> { (t, c) };
                seen[t, c] = true;
                for (var i = 0; i < group.Count; i++)
                    for (var dt = -2; dt <= 2; dt++)
                        for (var dc = -2; dc <= 2; dc++)
                        {
                            int t2 = group[i].T + dt, c2 = group[i].C + dc;
                            if (t2 < 0 || t2 >= times || c2 < 0 || c2 >= width || seen[t2, c2] || counts[t2, c2] == 0) continue;
                            seen[t2, c2] = true;
                            group.Add((t2, c2));
                        }
                groups.Add(group);
            }
        return groups;
    }

    /// <summary>Uses the new finds, but a car found before keeps its number, name and choices.</summary>
    public static List<CarShot> Match(List<CarShot> before, List<CarShot> found)
    {
        var next = before.Count == 0 ? 1 : before.Max(s => s.Id) + 1;
        var free = before.ToList();
        foreach (var shot in found.OrderBy(s => s.Peak))
        {
            if (free.Where(s => Math.Abs(s.Peak - shot.Peak) <= 0.6).MinBy(s => Math.Abs(s.Peak - shot.Peak)) is not { } same) { shot.Id = next++; continue; }
            free.Remove(same);
            (shot.Id, shot.Car, shot.Out, shot.Fixes) = (same.Id, same.Car, same.Out, same.Fixes);
            if (same.Peak == shot.Peak && same.Places.SequenceEqual(shot.Places)) (shot.Made, shot.Frames, shot.Tracks, shot.Version) = (same.Made, same.Frames, same.Tracks, same.Version);
        }
        return [.. found.OrderBy(s => s.Peak)];
    }
}
