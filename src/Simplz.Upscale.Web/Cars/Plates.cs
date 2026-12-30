namespace Simplz.Upscale.Web.Cars;

/// <summary>Tells plates from event number cards, follows them through a shot and blurs the plates.</summary>
public static class Plates
{
    private const int W = Follow.Width, H = Follow.Height, MaxGap = 6, RunOn = 3;

    private static double Common(Box a, Box b) => Math.Max(0, Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0)) * Math.Max(0, Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0));

    public static double Overlap(Box a, Box b) => Common(a, b) / (a.Width * a.Height + b.Width * b.Height - Common(a, b) + 1e-6);

    /// <summary>How much of the smaller box lies in the other.</summary>
    public static double Shared(Box a, Box b) => Common(a, b) / (Math.Min(a.Width * a.Height, b.Width * b.Height) + 1e-6);

    public static bool HasPlateSize(Box box) => box.Width <= 400 && box.Height <= 250;

    /// <summary>The model also finds the white cards with a car's number in the event. Those are white, not yellow, and not wide.</summary>
    public static bool IsCard(byte[] frame, Box box)
    {
        var (x0, y0, x1, y1) = Inside(box.X0, box.Y0, box.X1, box.Y1);
        if (x1 - x0 < 3 || y1 - y0 < 3) return false;
        int white = 0, yellow = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                int i = (y * W + x) * 3, r = frame[i], g = frame[i + 1], b = frame[i + 2], low = Math.Min(r, Math.Min(g, b));
                if (low > 130 && Math.Max(r, Math.Max(g, b)) - low < 45) white++;
                if (r > 120 && g > 100 && b < 0.6 * g) yellow++;
            }
        double all = (x1 - x0) * (y1 - y0);
        return white / all > 0.25 && yellow / all < 0.15 && (double)(x1 - x0) / (y1 - y0) < 1.3;
    }

    /// <summary>Joins the boxes of single frames into tracks. A track is a card when most of its boxes are.</summary>
    public static List<List<(int Frame, Box Box)>> Join(IReadOnlyList<List<Box>> frames)
    {
        var tracks = new List<List<(int Frame, Box Box)>>();
        for (var i = 0; i < frames.Count; i++)
            foreach (var box in frames[i].Where(HasPlateSize))
            {
                var track = tracks.Where(t => t[^1].Frame < i && i - t[^1].Frame <= MaxGap && Near(t[^1].Box, box, i - t[^1].Frame))
                    .MinBy(t => Math.Abs(t[^1].Box.X - box.X) + Math.Abs(t[^1].Box.Y - box.Y));
                if (track is null) tracks.Add(track = []);
                track.Add((i, box));
            }
        return tracks;
        static bool Near(Box a, Box b, int gap) =>
            Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < Math.Max(Math.Max(a.Width, a.Height), Math.Max(b.Width, b.Height)) * (0.8 + 0.3 * gap);
    }

    /// <summary>
    /// Describes every track and what to do with it: blur plates, leave cards, and leave what only the second look found
    /// until a person says otherwise. A person's choices always win.
    /// </summary>
    public static List<(PlateTrack Track, List<(int Frame, Box Box)> Boxes)> Decide(IReadOnlyList<List<Box>> found, IReadOnlyList<List<Box>> late, List<PlateFix> fixes)
    {
        List<(bool Late, List<(int Frame, Box Box)> Boxes)> tracks = [.. Join(found).Select(t => (false, t)), .. Join(late).Select(t => (true, t))];
        // A choice is for the closest track only. A grille that should stay sharp is often right above a plate that should not.
        var chosen = new bool?[tracks.Count];
        foreach (var fix in fixes)
        {
            var closest = tracks.Select((t, i) => (Index: i, Away: t.Boxes.Min(b => Away(b, fix)))).DefaultIfEmpty((Index: -1, Away: double.MaxValue)).MinBy(t => t.Away);
            if (closest.Away < double.MaxValue) chosen[closest.Index] = fix.Blur;
        }
        return [.. tracks.Select((t, i) =>
        {
            var card = t.Boxes.Count(b => b.Box.Card) * 2 >= t.Boxes.Count;
            var middle = t.Boxes[t.Boxes.Count / 2];
            return (new PlateTrack(i + 1, t.Boxes[0].Frame, t.Boxes[^1].Frame, middle.Frame, middle.Box, card, t.Late, chosen[i] ?? (!card && !t.Late)), t.Boxes);
        })];

        static double Away((int Frame, Box Box) at, PlateFix fix)
        {
            double frames = Math.Abs(at.Frame - fix.Frame), x = Math.Abs(at.Box.X - fix.X), y = Math.Abs(at.Box.Y - fix.Y);
            return frames <= 2 && x < 40 && y < 40 ? x + y + 10 * frames : double.MaxValue;
        }
    }

    /// <summary>Where to blur in each frame. Gaps are filled only inside a track, and its ends run on for a few frames.</summary>
    public static List<Box>[] Areas(int frames, IReadOnlyList<List<(int Frame, Box Box)>> tracks)
    {
        var areas = Enumerable.Range(0, frames).Select(_ => new List<Box>()).ToArray();
        foreach (var track in tracks)
        {
            for (var i = 0; i + 1 < track.Count; i++)
            {
                var step = track[i].Box.Step(track[i + 1].Box, track[i + 1].Frame - track[i].Frame);
                for (var f = track[i].Frame; f < track[i + 1].Frame; f++) areas[f].Add(track[i].Box.Move(step, f - track[i].Frame));
            }
            var into = track.Count > 1 ? track[0].Box.Step(track[1].Box, track[1].Frame - track[0].Frame) : Direction(track[0]);
            var onward = track.Count > 1 ? track[^2].Box.Step(track[^1].Box, track[^1].Frame - track[^2].Frame) : into;
            for (var f = Math.Max(0, track[0].Frame - RunOn); f < track[0].Frame; f++) areas[f].Add(track[0].Box.Move(into, f - track[0].Frame));
            for (var f = track[^1].Frame; f <= Math.Min(frames - 1, track[^1].Frame + RunOn); f++) areas[f].Add(track[^1].Box.Move(onward, f - track[^1].Frame));
        }
        return areas;

        // A plate that crosses the picture fast is too far away in the next frame to be joined, so each frame has a track of its own.
        // The closest box of the same size in a frame nearby then tells where it is going.
        Box Direction((int Frame, Box Box) at)
        {
            var (to, away) = (at, double.MaxValue);
            foreach (var other in tracks.SelectMany(t => ((int Frame, Box Box)[])[t[0], t[^1]]))
            {
                double apart = Math.Abs(other.Frame - at.Frame), x = Math.Abs(other.Box.X - at.Box.X), y = Math.Abs(other.Box.Y - at.Box.Y);
                if (apart is < 1 or > RunOn || Math.Min(other.Box.Width, at.Box.Width) < 0.5 * Math.Max(other.Box.Width, at.Box.Width) ||
                    Math.Min(other.Box.Height, at.Box.Height) < 0.5 * Math.Max(other.Box.Height, at.Box.Height) ||
                    x > 3 * at.Box.Width * apart || y > at.Box.Height * apart || x + y + 100 * apart >= away) continue;
                (to, away) = (other, x + y + 100 * apart);
            }
            return to.Frame > at.Frame ? at.Box.Step(to.Box, to.Frame - at.Frame) : to.Frame < at.Frame ? to.Box.Step(at.Box, at.Frame - to.Frame) : new Box(0, 0, 0, 0);
        }
    }

    public static void Blur(byte[] frame, IEnumerable<Box> areas)
    {
        foreach (var a in areas)
        {
            var (x0, y0, x1, y1) = Inside(a.X0 - 0.3 * a.Width, a.Y0 - 0.5 * a.Height, a.X1 + 0.3 * a.Width, a.Y1 + 0.5 * a.Height);
            if (x1 - x0 >= 3 && y1 - y0 >= 3) Picture.Blur(frame, W, x0, y0, x1, y1, Math.Max(6, (y1 - y0) * 0.45));
        }
    }

    /// <summary>How much a box differs between two versions of a frame; a blurred plate differs by more than 6.</summary>
    public static double Difference(byte[] a, byte[] b, Box box)
    {
        var (x0, y0, x1, y1) = Inside(box.X0, box.Y0, box.X1, box.Y1);
        long sum = 0;
        for (var y = y0; y < y1; y++) for (var i = (y * W + x0) * 3; i < (y * W + x1) * 3; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / Math.Max(1.0, (x1 - x0) * (y1 - y0) * 3);
    }

    private static (int, int, int, int) Inside(double x0, double y0, double x1, double y1) =>
        ((int)Math.Clamp(x0, 0, W), (int)Math.Clamp(y0, 0, H), (int)Math.Clamp(Math.Ceiling(x1), 0, W), (int)Math.Clamp(Math.Ceiling(y1), 0, H));
}
