using System.Diagnostics;
using System.Globalization;
using System.Text;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Timelines;

/// <summary>Turns a timeline into one video file. FFmpeg does all of it in one go, so nothing is compressed twice.</summary>
public static class Renderer
{
    /// <summary>A file of the library on this disk. Other is the second lens of a 360 camera, when the two are not joined.</summary>
    public sealed record Source(string File, string? Other, VideoKind Kind, bool Is360, bool HasSound, string Colours, int RateUp, int RateDown);

    private const string Font = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf";

    private static string N(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Returns the number of frames made. Size overrides the usual size of the shape.</summary>
    public static async Task<int> RunAsync(Timeline timeline, Quality quality, IReadOnlyDictionary<Guid, Source> sources, string folder, string output, int threads, Func<double, Task> report, CancellationToken ct, (int Width, int Height)? size = null)
    {
        var (w, h) = size ?? Timeline.SizeOf(timeline.Shape, quality);
        var around = timeline.Shape == Shape.Around;
        var first = timeline.Parts.Select(p => p.VideoId).OfType<Guid>().Select(id => sources[id]).FirstOrDefault(s => s.Kind == VideoKind.Video);
        var (up, down) = first is null ? (30, 1) : (first.RateUp, first.RateDown);
        if (quality == Quality.Draft) while (up > 30 * down) down *= 2;
        var rate = (double)up / down;
        var (inputs, count, graph) = (new List<string>(), 0, new StringBuilder());

        int Open(string file, params string[] before)
        {
            inputs.AddRange(before);
            inputs.AddRange(["-threads", "2", .. Processor.SafeInput, "-i", file]);
            return count++;
        }
        async Task<int> OpenPictureAsync(string file, double length)
        {
            // Read once with only safe formats allowed; the clean copy can then be repeated.
            var clean = file + ".png";
            if (!File.Exists(clean)) await Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", .. Processor.SafeInput, "-i", file, "-map", "0:v:0", "-frames:v", "1", "-vf", "scale='min(5760,iw)':-1", clean], ct);
            inputs.AddRange(["-loop", "1", "-framerate", $"{up}/{down}", "-t", N(length + 1), "-i", clean]);
            return count++;
        }

        // The main row. Every piece gets an exact number of frames and just as much sound, so nothing drifts apart.
        int Frames(double seconds) => Math.Max(1, (int)Math.Round(seconds * rate));
        var total = 0;
        for (var i = 0; i < timeline.Parts.Count; i++)
        {
            var part = timeline.Parts[i];
            var frames = Frames(part.Length);
            var source = part.VideoId is { } id ? sources[id] : null;
            string picture, sound;
            if (source is null) picture = $"color=c=black:s={w}x{h}:r={up}/{down}";
            else
            {
                var fit = part.Fill ? $"scale={w}:{h}:force_original_aspect_ratio=increase:out_color_matrix=bt709:out_range=tv,crop={w}:{h}"
                    : $"scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2:out_color_matrix=bt709:out_range=tv,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2";
                if (source.Kind == VideoKind.Picture) picture = $"[{await OpenPictureAsync(source.File, part.Length)}:v]{fit}";
                else
                {
                    string[] cut = ["-ss", N(part.From), "-t", N(part.To - part.From + 0.5)];
                    var a = Open(source.File, cut);
                    var speed = $"{source.Colours}setpts=(PTS-STARTPTS)/{N(part.Speed)},fps={up}/{down}";
                    var view = around ? $"output=e:yaw={part.Yaw}:w={w}:h={h}" : $"output=flat:yaw={part.Yaw}:pitch={part.Pitch}:{View(part.Field, w, h)}:w={w}:h={h}";
                    if (source.Other is { } other)
                    {
                        var b = Open(other, cut);
                        picture = $"[{a}:V:0][{b}:V:0]hstack=shortest=1,{speed},v360=input=dfisheye:ih_fov={timeline.LensAngle}:iv_fov={timeline.LensAngle}:{view}";
                    }
                    else picture = $"[{a}:V:0]{speed}," + (source.Is360 && !(around && part.Yaw == 0) ? $"v360=input=e:{view}" : fit);
                    if (source.HasSound && part.Volume > 0) { sound = $"[{a}:a:0]{Sound}{Tempo(part.Speed)},volume={N(part.Volume / 100.0)}"; goto known; }
                }
            }
            sound = "anullsrc=r=48000:cl=stereo";
        known:
            graph.Append(CultureInfo.InvariantCulture, $"{picture},setsar=1,format=yuv420p,tpad=stop=-1:stop_mode=clone,trim=end_frame={frames},setpts=N/({up}/{down})/TB,fps={up}/{down}[p{i}];");
            graph.Append(CultureInfo.InvariantCulture, $"{sound},apad,atrim=end={N(frames / rate)},asetpts=N/SR/TB[s{i}];");
            if (i == 0) { graph.Append("[p0]null[v0];[s0]anull[a0];"); total = frames; continue; }
            var fade = (int)Math.Round(part.Fade * rate);
            graph.Append(fade > 0
                ? $"[v{i - 1}][p{i}]xfade=transition=fade:duration={N(fade / rate)}:offset={N((total - fade) / rate)},fps={up}/{down}[v{i}];[a{i - 1}][s{i}]acrossfade=d={N(fade / rate)}[a{i}];"
                : $"[v{i - 1}][a{i - 1}][p{i}][s{i}]concat=n=2:v=1:a=1[c{i}][a{i}];[c{i}]fps={up}/{down}[v{i}];");
            total += frames - fade;
        }
        var length = total / rate;

        // Layers, from the lowest to the highest.
        var now = $"v{timeline.Parts.Count - 1}";
        var sounds = new List<string> { $"a{timeline.Parts.Count - 1}" };
        for (var i = 0; i < timeline.Layers.Count; i++)
        {
            var layer = timeline.Layers[i];
            var last = Math.Min(layer.Length, length - layer.At);
            if (last < 0.05) continue;
            var shown = $"enable='between(t,{N(layer.At)},{N(layer.At + last)})'";
            if (layer.Kind == LayerKind.Text)
            {
                var file = Path.Combine(folder, $"text-{i}.txt");
                await File.WriteAllTextAsync(file, layer.Text.ReplaceLineEndings("\n"), new UTF8Encoding(false), ct);
                var tall = Math.Max(4, layer.Size * h / 100);
                var alpha = N(layer.Opacity / 100.0) + (layer.FadeIn > 0 ? $"*clip((t-{N(layer.At)})/{N(layer.FadeIn)},0,1)" : "") + (layer.FadeOut > 0 ? $"*clip(({N(layer.At + layer.Length)}-t)/{N(layer.FadeOut)},0,1)" : "");
                graph.Append(CultureInfo.InvariantCulture, $"[{now}]drawtext=fontfile={Font}:textfile={file}:expansion=none:text_align=C:fontsize={tall}:fontcolor=0x{layer.Colour[1..]}:borderw={Math.Max(1, tall / 14)}:bordercolor=black@0.7:x=w*{layer.X}/100-tw/2:y=h*{layer.Y}/100-th/2:alpha='{alpha}':{shown}[l{i}];");
                now = $"l{i}";
                continue;
            }
            var source = sources[layer.VideoId!.Value];
            var input = source.Kind == VideoKind.Picture ? await OpenPictureAsync(source.File, last) : Open(source.File, "-ss", N(layer.From), "-t", N(last));
            if (layer.Kind != LayerKind.Sound)
            {
                var fades = (layer.FadeIn > 0 ? $",fade=t=in:st=0:d={N(layer.FadeIn)}:alpha=1" : "") + (layer.FadeOut > 0 ? $",fade=t=out:st={N(layer.Length - layer.FadeOut)}:d={N(layer.FadeOut)}:alpha=1" : "");
                var see = layer.Opacity < 100 ? $",colorchannelmixer=aa={N(layer.Opacity / 100.0)}" : "";
                graph.Append(CultureInfo.InvariantCulture, $"[{input}:{(source.Kind == VideoKind.Picture ? "v" : "V:0")}]{source.Colours}setpts=PTS-STARTPTS,fps={up}/{down},scale={Math.Max(2, layer.Size * w / 200 * 2)}:-2:out_color_matrix=bt709:out_range=tv,format=yuva420p{fades}{see},setpts=PTS+{N(layer.At)}/TB[o{i}];");
                graph.Append(CultureInfo.InvariantCulture, $"[{now}][o{i}]overlay=x=W*{layer.X}/100-w/2:y=H*{layer.Y}/100-h/2:eof_action=pass:{shown}[l{i}];");
                now = $"l{i}";
            }
            if (source.HasSound && layer.Volume > 0 && source.Kind != VideoKind.Picture)
            {
                var fades = (layer.FadeIn > 0 ? $",afade=t=in:st=0:d={N(layer.FadeIn)}" : "") + (layer.FadeOut > 0 ? $",afade=t=out:st={N(layer.Length - layer.FadeOut)}:d={N(layer.FadeOut)}" : "");
                graph.Append(CultureInfo.InvariantCulture, $"[{input}:a:0]{Sound},volume={N(layer.Volume / 100.0)}{fades},adelay={(int)Math.Round(layer.At * 1000)}:all=1[m{i}];");
                sounds.Add($"m{i}");
            }
        }
        graph.Append(CultureInfo.InvariantCulture, $"[{now}]trim=end_frame={total},format=yuv420p[v];");
        graph.Append(sounds.Count == 1 ? $"[{sounds[0]}]" : string.Concat(sounds.Select(s => $"[{s}]")) + $"amix=inputs={sounds.Count}:duration=first:normalize=0,");
        graph.Append(CultureInfo.InvariantCulture, $"alimiter=limit=0.95:level=0,atrim=end={N(length)}[a]");

        string[] encode = w > 4096 || h > 4096
            ? ["-c:v", "libx265", "-preset", "superfast", "-crf", "20", "-x265-params", $"log-level=error:pools={threads}", "-tag:v", "hvc1", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-movflags", "+faststart"]
            : [.. Follow.Encode(quality == Quality.Draft ? 26 : 18, threads).SkipWhile(a => a != "-c:v")];
        var script = Path.Combine(folder, "graph.txt");
        await File.WriteAllTextAsync(script, graph.ToString(), ct);
        await EncodeAsync(["-filter_complex_threads", $"{threads}", .. inputs, "-/filter_complex", script, "-map", "[v]", "-map", "[a]", "-r", $"{up}/{down}", .. encode, "-c:a", "aac", "-b:a", "192k", output], length, report, ct);
        var made = await Processor.RunAsync("ffprobe", ["-v", "error", "-count_packets", "-select_streams", "v:0", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", output], ct);
        return int.Parse(made.Trim().Trim(','), CultureInfo.InvariantCulture) == total ? total : throw new InvalidOperationException($"The result has {made.Trim()} frames instead of {total}.");
    }

    private const string Sound = "aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=stereo";

    /// <summary>FFmpeg changes the speed of sound by a factor of two at most in one step.</summary>
    private static string Tempo(double speed) => speed switch { 1 => "", < 0.5 => $",atempo=0.5,atempo={N(speed * 2)}", > 2 => $",atempo=2,atempo={N(speed / 2)}", _ => $",atempo={N(speed)}" };

    /// <summary>The degrees chosen fit in the longest side; the other side follows from the shape.</summary>
    private static string View(int field, int w, int h)
    {
        double Other(double ratio) => Math.Atan(Math.Tan(field * Math.PI / 360) * ratio) * 360 / Math.PI;
        return w >= h ? $"h_fov={field}:v_fov={N(Other((double)h / w))}" : $"h_fov={N(Other((double)w / h))}:v_fov={field}";
    }

    /// <summary>Runs FFmpeg and tells how far it is.</summary>
    internal static async Task EncodeAsync(string[] args, double seconds, Func<double, Task> report, CancellationToken ct)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in (string[])["-v", "error", "-nostdin", "-y", "-progress", "pipe:1", .. args]) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        try
        {
            var error = process.StandardError.ReadToEndAsync(ct);
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal)) await report(long.TryParse(line[12..], out var at) ? at / 1e6 / seconds : 0);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new InvalidOperationException("ffmpeg failed: " + (await error).Trim());
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }
}
