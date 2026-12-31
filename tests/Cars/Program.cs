// Checks finding cars, following them, blurring and 360 tagging on small generated videos. Needs FFmpeg, no model and no recordings.
// Usage: dotnet run --project tests/Cars
using Simplz.Upscale.Web;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

const int W = 1920, H = 1080;
var failed = 0;
void Check(string name, bool ok, object? detail = null)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok ? "" : $"  [{detail}]"));
    if (!ok) failed++;
}
var folder = Directory.CreateTempSubdirectory("cars-").FullName;
string In(string name) => Path.Combine(folder, name);
Task<string> Ffmpeg(params string[] args) => Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", .. args], default);
try
{
    // 360 tag, with the index at the end and at the start of the file
    foreach (var (name, flags) in (ValueTuple<string, string[]>[])[("index last", []), ("index first", ["-movflags", "+faststart"])])
    {
        string plain = In("plain.mp4"), tagged = In("tagged.mp4");
        await Ffmpeg(["-f", "lavfi", "-i", "testsrc2=s=640x320:r=25:d=2", "-f", "lavfi", "-i", "sine=440:d=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", .. flags, plain]);
        Check($"{name}: not 360 before", !(await Clip.ReadAsync(plain, default)).Is360);
        await Spherical.TagAsync(plain, tagged);
        Check($"{name}: 360 after", (await Clip.ReadAsync(tagged, default)).Is360);
        Check($"{name}: picture and sound unchanged", await Ffmpeg("-i", plain, "-f", "framemd5", "-") == await Ffmpeg("-i", tagged, "-f", "framemd5", "-"));
        try { await Spherical.TagAsync(tagged, In("twice.mp4")); Check($"{name}: refuses to tag twice", false); }
        catch (NotSupportedException) { Check($"{name}: refuses to tag twice", true); }
    }
    await File.WriteAllBytesAsync(In("bad.mp4"), [0, 0, 0, 9, .. "moov"u8, 1, 0, 0, 0, 0]);
    try { await Spherical.TagAsync(In("bad.mp4"), In("twice.mp4")); Check("damaged file refused", false); }
    catch (NotSupportedException) { Check("damaged file refused", true); }

    // A block that drives to the right and later back to the left, biggest halfway. Once as a normal video, once as 360.
    foreach (var (is360, w, h) in (ValueTuple<bool, int, int>[])[(false, 1920, 1080), (true, 1920, 960)])
    {
        var name = is360 ? "360" : "flat";
        var file = In($"road-{name}.mp4");
        await using (var writer = new FrameWriter(w, h, "25", "-f", "lavfi", "-i", "sine=440", "-shortest", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", "-pix_fmt", "yuv420p", "-c:a", "aac", file))
        {
            var frame = new byte[w * h * 3];
            for (var i = 0; i < 25 * 22; i++)
            {
                Array.Fill(frame, (byte)160);
                foreach (var (start, right) in ((double, bool)[])[(4, true), (13, false)])
                {
                    var part = (i / 25.0 - start) / 5; // each crossing takes five seconds
                    if (part is <= 0 or >= 1) continue;
                    if (!right) part = 1 - part;
                    double x = (0.15 + 0.7 * part) * w, size = 60 + 100 * (1 - Math.Abs(2 * part - 1)), y = h * 0.55;
                    for (var r = (int)(y - size / 2); r < y + size / 2; r++)
                        for (var c = Math.Max(0, (int)(x - size)); c < Math.Min(w, x + size); c++) (frame[(r * w + c) * 3], frame[(r * w + c) * 3 + 1], frame[(r * w + c) * 3 + 2]) = (230, 40, 40);
                }
                await writer.WriteAsync(frame, default);
            }
            await writer.FinishAsync(default);
        }
        var clip = await Clip.ReadAsync(file, default) with { Is360 = is360 };
        var motion = await Motion.ScanAsync(clip, 4, _ => Task.CompletedTask, default);
        motion.Save(In("motion.gz"));
        motion = Motion.Load(File.OpenRead(In("motion.gz")));
        var road = motion.GuessRoad();
        Check($"{name}: road guess holds the block", road.Top <= 0.5 * motion.Rows && road.Bottom >= 0.6 * motion.Rows, road);
        var shots = Motion.Match([], motion.FindCars(road, 40, 40));
        Check($"{name}: two cars, each largest halfway", shots.Count == 2 && Math.Abs(shots[0].Peak - 6.5) < 0.6 && Math.Abs(shots[1].Peak - 15.5) < 0.6, string.Join(", ", shots.Select(s => s.Peak)));
        if (shots.Count != 2) continue;
        Check($"{name}: directions", shots[0].Places[0].X < shots[0].Places[^1].X && shots[1].Places[0].X > shots[1].Places[^1].X);
        shots[1].Car = "Blue one";
        var again = Motion.Match([shots[1]], motion.FindCars(road, 40, 40));
        Check($"{name}: numbers and names stay when others are dropped", again[1].Id == shots[1].Id && again[1].Car == "Blue one" && again[0].Id != again[1].Id);

        var output = In($"shot-{name}.mp4");
        var count = await Follow.RenderAsync(clip, shots[0], motion.Rows, motion.Columns, motion.Rate, output, 8, default);
        var made = await Clip.ReadAsync(output, default);
        Check($"{name}: shot is 3.4 seconds of 1080p with sound", count == 85 && made is { Width: W, Height: H, HasSound: true } && made.RateText == "25/1", (count, made));
        await using var reader = new FrameReader("-i", output, "-map", "0:v", "-pix_fmt", "rgb24");
        var picture = new byte[W * H * 3];
        double worst = 0, jump = 0, last = double.NaN;
        for (var f = 0; await reader.NextAsync(picture, default); f++)
        {
            double sum = 0, red = 0;
            for (var i = 0; i < W * H; i += 7) if (picture[i * 3] > 170 && picture[i * 3 + 1] < 110) { sum += i % W; red++; }
            var centre = red == 0 ? 0 : sum / red;
            worst = Math.Max(worst, Math.Abs(centre - W / 2.0));
            if (f > 0) jump = Math.Max(jump, Math.Abs(centre - last));
            last = centre;
        }
        Check($"{name}: car stays near the middle, without jumps", worst < 250 && jump < 40, (worst, jump));
    }

    // The camera, with a car that passes quickly halfway and measurements that are up to a block off
    {
        var random = new Random(1);
        List<double> at = [.. Enumerable.Range(-2, 21).Select(i => i * 6.0)];
        double Car(double f) => 60 + 40 * Math.Atan((f - 51) / 12);
        List<double> x = [.. at.Select(f => Car(f) + random.NextDouble() * 2 - 1)], wide = [.. at.Select(_ => 24.0)], middle = [.. at.Select(_ => 50.0)];
        static double Shake(double[] v) => Math.Sqrt(Enumerable.Range(0, v.Length - 3).Average(i => Math.Pow(v[i + 3] - 3 * v[i + 2] + 3 * v[i + 1] - v[i], 2)));
        var path = Camera.Plan(at, x, wide, middle, 102, 30, 1.7, 41, 73, null);
        var off = path.X.Select((v, f) => Math.Abs(v - Car(f)) / path.View[f]).Max();
        double[] straight = [.. Enumerable.Range(0, 102).Select(f => { var k = at.FindLastIndex(t => t <= f); return x[k] + (x[k + 1] - x[k]) * (f - at[k]) / 6; })];
        Check("camera is much calmer than the measurements", Shake(path.X) < Shake(straight) / 10, (Shake(path.X), Shake(straight)));
        Check("camera keeps the car in view", off < 0.15 && path.View.All(v => Math.Abs(v - 41) < 0.01) && path.Y.All(v => Math.Abs(v - 50) < 0.01), off);
        x[9] += 30;
        Check("one wrong measurement hardly matters", Camera.Plan(at, x, wide, middle, 102, 30, 1.7, 41, 73, null).X.Zip(path.X, (a, b) => Math.Abs(a - b)).Max() < 6);
        var inside = Camera.Plan(at, [.. at.Select(f => 2.0 * f)], wide, middle, 102, 30, 1.7, 41, 73, 160);
        Check("camera stops gently at the edge", inside.X.Zip(inside.View, (a, v) => a - v / 2 >= -1e-9 && a + v / 2 <= 160 + 1e-9).All(ok => ok) && Shake(inside.X) < 0.1, Shake(inside.X));
    }

    // Two cars that meet: a large one to the left and a small one to the right
    {
        var samples = Enumerable.Range(0, 80).Select(_ => new byte[60 * 200]).ToList();
        void Drive(int from, double start, double speed, int large, int top, int bottom)
        {
            for (var t = from; t < 80; t++)
            {
                var half = (int)(large * (1 - Math.Abs(start + speed * (t - from) - 100) / 130)); // largest in the middle
                for (var c = (int)(start + speed * (t - from)) - half; c <= start + speed * (t - from) + half; c++)
                    if (c is >= 0 and < 200) for (var r = top; r < bottom; r++) samples[t][r * 200 + c] = 1;
            }
        }
        Drive(10, 195, -8, 14, 10, 45); Drive(18, 5, 6, 9, 20, 30);
        var met = new Motion(60, 200, 5, samples).FindCars(new Road(0, 60, 0, 200), 50, 40);
        Check("two cars that meet are both found", met.Count == 2 && met.Any(s => s.Places[^1].X < 40) && met.Any(s => s.Places[^1].X > 150), string.Join(", ", met.Select(s => (s.Peak, s.Places[0].X, s.Places[^1].X))));
    }

    // Time left
    Check("time left waits for a fair guess", TimeLeft.Text(2, 60) is null && TimeLeft.Text(50, 4) is null && TimeLeft.Text(100, 60) is null);
    RestoreJob Running(string stage) => new() { Status = RestoreStatus.Running, LastSeen = DateTimeOffset.UtcNow, Percent = 25, Seconds = 300, Stage = stage };
    Check("time left is said once", TimeLeft.Of(Running("Improving part 3 of 9 · about 1.9 hours left")) is null && TimeLeft.Of(Running("Improving part 1 of 9")) == "about 15 min left");
    Check("time left in words", (TimeLeft.Text(90, 100), TimeLeft.Text(25, 300), TimeLeft.Text(10, 1000), TimeLeft.Text(50, 3600)) is
        ("less than a minute left", "about 15 min left", "about 2 h 30 min left", "about 1 h left"), (TimeLeft.Text(90, 100), TimeLeft.Text(25, 300), TimeLeft.Text(10, 1000), TimeLeft.Text(50, 3600)));

    // Plates and cards, with made-up boxes: found on frames 10 to 29, but not on 15 to 17
    var frames = new List<byte[]>();
    var found = new List<List<Box>>();
    for (var i = 0; i < 40; i++)
    {
        var frame = new byte[W * H * 3];
        Array.Fill(frame, (byte)70);
        int x = 300 + i * 10;
        void Paint(int y, int w, int h, (byte, byte, byte) colour, int border)
        {
            for (var r = 0; r < h; r++)
                for (var c = 0; c < w; c++)
                {
                    var ink = r >= border && r < h - border && c >= 2 * border && c < w - 2 * border && c / 4 % 2 == 1;
                    var at = ((y + r) * W + x + c) * 3;
                    (frame[at], frame[at + 1], frame[at + 2]) = ink ? ((byte)20, (byte)20, (byte)20) : colour;
                }
        }
        Paint(400, 100, 100, (235, 235, 235), 15);
        Paint(560, 120, 30, (220, 190, 20), 5);
        Paint(800, 120, 30, (235, 235, 235), 5);
        frames.Add(frame);
        Box[] boxes = [new(x, 400, x + 100, 500), new(x, 560, x + 120, 590), new(x, 800, x + 120, 830)];
        found.Add(i is >= 10 and <= 29 and not (15 or 16 or 17) ? [.. boxes.Select(b => b with { Card = Plates.IsCard(frame, b) })] : []);
    }
    List<int>[] Blurred(List<PlateFix> fixes)
    {
        var areas = Plates.Areas(40, [.. Plates.Decide(found, [], fixes).Where(t => t.Track.Blur).Select(t => t.Boxes)]);
        return [.. (((int, int, int)[])[(400, 500, 100), (560, 590, 120), (800, 830, 120), (510, 540, 100)])
            .Select(p => Enumerable.Range(0, 40).Where(i =>
            {
                var copy = (byte[])frames[i].Clone();
                Plates.Blur(copy, areas[i]);
                return Plates.Difference(frames[i], copy, new Box(300 + i * 10, p.Item1, 300 + i * 10 + p.Item3, p.Item2)) > 6;
            }).ToList())];
    }
    var tracks = Plates.Decide(found, [], []);
    Check("card, plate, plate", tracks.Select(t => t.Track.Card).SequenceEqual((bool[])[true, false, false]), string.Join(", ", tracks.Select(t => t.Track)));
    // 90 pixels a frame, so that every frame is a track of its own
    var fast = Plates.Decide([.. Enumerable.Range(0, 30).Select(f => f is >= 10 and < 15 ? new List<Box> { new(f * 90, 500, f * 90 + 60, 540) } : [])], [], []);
    var follows = Plates.Areas(30, [.. fast.Select(t => t.Boxes)]);
    Check("blur keeps up with a fast plate before and after it is seen", fast.Count == 5 && Enumerable.Range(7, 11).All(f => follows[f].Any(b => Math.Abs(b.X - f * 90 - 30) < 1)), string.Join(", ", follows.Select(a => a.Count)));
    var result = Blurred([]);
    var expected = Enumerable.Range(7, 26).ToList();
    Check("yellow plate blurred on frames 7 to 32", result[1].SequenceEqual(expected), string.Join(",", result[1]));
    Check("white plate blurred on frames 7 to 32", result[2].SequenceEqual(expected), string.Join(",", result[2]));
    Check("card and the space between stay readable", result[0].Count == 0 && result[3].Count == 0);
    result = Blurred([new PlateFix(20, 550, 450, true), new PlateFix(20, 560, 575, false)]);
    Check("a person's choice wins", result[0].SequenceEqual(expected) && result[1].Count == 0 && result[2].SequenceEqual(expected));
    // Something found once, 30 pixels above the yellow plate, such as a grille.
    found[20].Add(new Box(500, 535, 620, 555));
    result = Blurred([new PlateFix(20, 560, 545, false)]);
    Check("a choice does not touch a plate close by", result[1].SequenceEqual(expected) && Plates.Decide(found, [], [new PlateFix(20, 560, 545, false)]).Count(t => !t.Track.Blur) == 2, string.Join(",", result[1]));

    var merged = PlateFinder.Merge([new Box(200, 100, 260, 140, 0.9), new Box(100, 100, 260, 142, 0.6), new Box(100, 300, 200, 400, 0.8), new Box(0, 0, 900, 500, 0.95)]);
    Check("a part of a plate grows to the whole plate", merged.Count == 2 && merged[0] is { X0: 100, X1: 260, Y1: 142 }, string.Join(", ", merged));

    // Putting shots together
    for (var i = 0; i < 2; i++) await Ffmpeg("-f", "lavfi", "-i", $"color={(i == 0 ? "red" : "blue")}:s=1920x1080:r=30000/1001", "-f", "lavfi", "-i", "sine=440:r=48000", "-frames:v", $"{40 + 11 * i}", "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", In($"part{i}.mp4"));
    await Editor.JoinAsync([In("part0.mp4"), In("part1.mp4")], [40, 51], In("both.mp4"), 4, default); // throws when frames are missing or extra
    await Ffmpeg("-i", In("part1.mp4"), "-an", "-c", "copy", In("silent.mp4"));
    await Editor.JoinAsync([In("silent.mp4"), In("part0.mp4")], [51, 40], In("mixed.mp4"), 4, default);
    Check("a shot without sound joins one with sound", (await Clip.ReadAsync(In("mixed.mp4"), default)).HasSound);
    await using var both = new FrameReader("-i", In("both.mp4"), "-map", "0:v", "-pix_fmt", "rgb24");
    var one = new byte[W * H * 3];
    var red2 = new List<bool>();
    while (await both.NextAsync(one, default)) red2.Add(one[0] > one[2]);
    Check("cut falls on the right frame", red2.Count == 91 && red2.IndexOf(false) == 40 && !red2.Skip(40).Contains(true), $"{red2.Count}, {red2.IndexOf(false)}");
    Check("frame rates", Clip.PickRate("30000/1001", "17994000/600399") == (30000, 1001) && Clip.PickRate("90000/1", "29970/1003") == (30, 1) && Clip.PickRate("120/1", "120/1") == (120, 2));
}
finally { Directory.Delete(folder, true); }
Console.WriteLine($"\n{failed} failed");
return failed == 0 ? 0 : 1;
