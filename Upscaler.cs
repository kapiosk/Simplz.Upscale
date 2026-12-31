using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simplz.Upscale;

/// <summary>
/// Cleans a video, runs it through Real-ESRGAN or the sharpener in segments, mixes the result with a plain
/// resize of the original, and puts the untouched sound back. Finished segments are kept in
/// work/, so an interrupted run continues where it stopped.
/// </summary>
public sealed class Upscaler(Options options, Action<int, int>? segmentDone = null)
{
    private const double MaxDurationDrift = 0.15;

    private static readonly JsonSerializerOptions SettingsFormat = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private VideoInfo _original = null!; // before trimming
    private readonly string _video2x = Path.Combine(options.Root, "tools", "video2x", "video2x.exe");

    public void Run(Job job)
    {
        if (!job.Redraw && !File.Exists(_video2x)) throw new InvalidOperationException($"Video2X not found at {_video2x} (see README)");

        var source = Path.Combine(options.Folder, job.File);
        if (!File.Exists(source)) throw new InvalidOperationException("source file not found");

        var isPreview = options.Start is not null || options.Duration is not null;
        var name = Path.GetFileNameWithoutExtension(job.File);
        var output = Path.Combine(options.Folder, $"{name}.{(isPreview ? "preview" : job.Restore is null ? "upscaled" : "restored")}.mkv");
        if (File.Exists(output) && !isPreview)
        {
            Log.Write($"SKIP {job.File}: {Path.GetFileName(output)} already exists");
            return;
        }

        var info = Probe(source);
        _original = info;
        if (job.Restore is { } restore)
        {
            // The colour step always writes standard-definition colour, and the crop sets the new picture shape.
            info = info with { ColorSpace = "smpte170m" };
            if (restore.Crop?.Split(':') is { } crop) info = info with { Width = int.Parse(crop[0]), Height = int.Parse(crop[1]) };
        }
        var size = OutputSize(info);
        var work = Path.Combine(options.Root, "work", isPreview ? name + ".preview" : name);
        if (isPreview && Directory.Exists(work)) Directory.Delete(work, recursive: true);
        Directory.CreateDirectory(work);

        // Segments made with other settings must not be mixed into this run.
        var settings = JsonSerializer.Serialize(new { job, info, size.Width, size.Height, options.Start, options.Duration, options.SegmentSeconds }, SettingsFormat);
        var settingsFile = Path.Combine(work, "settings.json");
        if (File.Exists(settingsFile) && File.ReadAllText(settingsFile) != settings)
            throw new InvalidOperationException($"settings changed since the last run; delete {work} to start again");
        File.WriteAllText(settingsFile, settings);

        Log.Write($"START {job.File}: {info.Width}x{info.Height} -> {size.Width}x{size.Height}, AI {job.Strength:P0}");

        SplitClean(job, source, info, work);
        var segments = Directory.GetFiles(work, "in_*.mkv").Order(StringComparer.Ordinal).ToArray();
        var totalFrames = 0;

        for (var i = 0; i < segments.Length; i++)
        {
            segmentDone?.Invoke(i, segments.Length);
            totalFrames += ProcessSegment(job, info, size, segments[i], i > 0 ? segments[i - 1] : null, $"{i + 1}/{segments.Length}");
        }

        segmentDone?.Invoke(segments.Length, segments.Length);
        Join(job, source, output, work, segments, totalFrames, info);
        Directory.Delete(work, recursive: true);
        Log.Write($"DONE {job.File} -> {Path.GetFileName(output)}");
    }

    /// <summary>Removes compression blocks and light noise, and cuts the video at exact frame boundaries.</summary>
    private void SplitClean(Job job, string source, VideoInfo info, string work)
    {
        var marker = Path.Combine(work, "split.done");
        if (File.Exists(marker)) return;

        List<string> input = [];
        if (options.Start is { } start) input.AddRange(["-ss", Text(start)]);
        if (options.Duration is { } duration) input.AddRange(["-t", Text(duration)]);
        input.AddRange(["-i", source]);

        var clean = "deblock=filter=weak:block=8,hqdn3d=1.5:1.5:4:4,format=yuv420p";
        if (job.Restore is { } r)
        {
            if (r.FindStripes && r.StripeFrequency is null)
                r = r with { StripeFrequency = Restorer.FindStripes(source, info with { Width = _original.Width, Height = _original.Height }, r, options.Start, options.Duration) };
            var steady = r.Steady ? Pulse.WriteSteps(source, input, info.FrameRate, Restorer.ParseRate(info.FrameRate), Restorer.GeometryFilters(r), work) : "";
            clean = $"{Restorer.GeometryFilters(r)}{steady}deblock=filter=weak:block=8,{Restorer.RepairFilters(r)}," +
                    Restorer.WriteSceneColours(source, input, info.FrameRate, r, steady, work);
        }

        // Hundreds of scenes make a long filter, so it goes in a file rather than on the command line.
        // A constant frame rate keeps picture and sound together; start_time=0 fills any gap at the start.
        var filterFile = Path.Combine(work, "filter.txt");
        File.WriteAllText(filterFile, $"fps={info.FrameRate}:start_time=0,{clean}");

        List<string> args = ["-v", "error", "-y", .. input];
        args.AddRange([
            "-map", "0:v:0", "-an", "-sn", "-dn",
            "-/filter:v", filterFile, "-colorspace", info.ColorSpace,
            // Video2X loses the last two frames of any input that has B-frames, hence -bf 0.
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "10", "-bf", "0",
            "-force_key_frames", $"expr:gte(t,n_forced*{options.SegmentSeconds})",
            "-f", "segment", "-segment_time", Text(options.SegmentSeconds), "-reset_timestamps", "1",
            Path.Combine(work, "in_%04d.mkv")]);
        Tool.Run("ffmpeg", work, [.. args]);
        File.WriteAllText(marker, "");
    }

    private int ProcessSegment(Job job, VideoInfo info, (int Width, int Height) size, string input, string? previous, string label)
    {
        var finished = input.Replace("in_", "out_");
        var frames = CountFrames(input);
        if (File.Exists(finished) && CountFrames(finished) == frames) return frames;

        var started = DateTime.Now;
        var aiInput = input;
        if (!job.Redraw && job.AiInputHeight is { } height)
        {
            aiInput = input.Replace("in_", "small_");
            Tool.Run("ffmpeg", options.Root, "-v", "error", "-y", "-i", input, "-vf", $"scale=-2:{height}:flags=area",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "8", "-bf", "0", aiInput);
        }

        var ai = input.Replace("in_", "ai_");
        if (job.Redraw) Redraw(input, previous, ai);
        else Tool.Run(_video2x, Path.GetDirectoryName(_video2x)!, "--no-progress", "--log-level", "error",
            "-i", aiInput, "-o", ai, "-p", "realesrgan", "--realesrgan-model", "realesr-animevideov3",
            "-s", "2", "-e", "crf=10", "-e", "preset=veryfast");

        var aiFrames = CountFrames(ai);
        if (aiFrames != frames) throw new InvalidOperationException($"segment {label}: AI returned {aiFrames} of {frames} frames");

        // Number the frames of both inputs identically so the mix never pairs different moments.
        var timing = $"settb=AVTB,setpts=N/({info.FrameRate})/TB";
        var resize = $"scale={size.Width}:{size.Height}:flags=lanczos,setsar=1,format=yuv420p";
        var temporary = finished + ".tmp.mkv";
        Tool.Run("ffmpeg", options.Root, "-v", "error", "-y", "-i", ai, "-i", input, "-filter_complex",
            $"[0:v]{timing},{resize}[a];[1:v]{timing},{resize}[b];[a][b]blend=all_mode=normal:all_opacity={Text(job.Strength)}[v]",
            "-map", "[v]", "-r", info.FrameRate, "-c:v", "libx264", "-preset", "medium", "-crf", "18",
            "-colorspace", info.ColorSpace, "-color_primaries", info.Primaries, "-color_trc", info.Transfer, "-color_range", "tv",
            temporary);

        var written = CountFrames(temporary);
        if (written != frames) throw new InvalidOperationException($"segment {label}: wrote {written} of {frames} frames");
        File.Move(temporary, finished, overwrite: true);
        File.Delete(ai);
        if (aiInput != input) File.Delete(aiInput);

        Log.Write($"  segment {label}: {frames} frames in {(DateTime.Now - started).TotalSeconds:F0}s");
        return frames;
    }

    /// <summary>
    /// The sharpener builds on the pictures it saw before, so every segment gets the end of the previous one as a
    /// lead-in. Without it the look would jump where segments meet.
    /// </summary>
    private void Redraw(string input, string? previous, string output)
    {
        const int leadIn = 32;
        var (sent, skip) = (input, 0);
        if (previous is not null && CountFrames(previous) is var before)
        {
            skip = Math.Min(leadIn, before);
            sent = input.Replace("in_", "lead_");
            Tool.Run("ffmpeg", options.Root, "-v", "error", "-y", "-i", previous, "-i", input, "-filter_complex",
                $"[0:v]trim=start_frame={before - skip},setpts=PTS-STARTPTS[a];[a][1:v]concat=n=2:v=1[v]", "-map", "[v]", "-fps_mode", "passthrough",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "8", "-bf", "0", sent);
        }
        Sharpener.Redraw(sent, output, skip);
        if (sent != input) File.Delete(sent);
    }

    private void Join(Job job, string source, string output, string work, string[] segments, int totalFrames, VideoInfo info)
    {
        var list = Path.Combine(work, "list.txt");
        File.WriteAllLines(list, segments.Select(s => $"file '{Path.GetFileName(s).Replace("in_", "out_")}'"));

        var temporary = Path.Combine(work, "joined.mkv");
        List<string> args = ["-v", "error", "-y", "-f", "concat", "-safe", "0", "-i", list];
        if (options.Start is { } start) args.AddRange(["-ss", Text(start)]);
        if (options.Duration is { } duration) args.AddRange(["-t", Text(duration)]);
        args.AddRange(["-i", source, "-map", "0:v:0", "-map", "1:a?", "-c:v", "copy",
            "-map_metadata", "1"]);
        if (job.Restore?.SoundNoiseReduction is { } reduction)
            args.AddRange(["-af", Restorer.SoundFilter(reduction), "-c:a", "aac", "-b:a", "192k"]);
        else // Copied sound cannot be cut at an exact moment, so previews re-encode it.
            args.AddRange(["-c:a", options.Start is null && options.Duration is null ? "copy" : "aac"]);
        args.Add(temporary);
        Tool.Run("ffmpeg", work, [.. args]);

        var frames = CountFrames(temporary);
        if (frames != totalFrames) throw new InvalidOperationException($"joined file has {frames} of {totalFrames} frames");

        var expected = options.Duration ?? info.Duration;
        var actual = totalFrames / ParseRate(info.FrameRate);
        if (Math.Abs(actual - expected) > MaxDurationDrift)
            throw new InvalidOperationException($"picture is {actual:F2}s but the original is {expected:F2}s");

        File.Move(temporary, output, overwrite: options.Duration is not null || options.Start is not null);
    }

    /// <summary>Doubles the height (1080 at least, never above 1440) and converts to square pixels.</summary>
    public static (int Width, int Height) OutputSize(VideoInfo info)
    {
        var height = info.Height >= 1080 ? info.Height : Math.Clamp(info.Height * 2, 1080, 1440);
        var width = height * info.Width * info.PixelAspect / info.Height;
        return ((int)Math.Round(width / 2) * 2, height / 2 * 2);
    }

    private static VideoInfo Probe(string file)
    {
        using var json = JsonDocument.Parse(Tool.Run("ffprobe", ".", "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=width,height,sample_aspect_ratio,r_frame_rate,duration,color_space,color_primaries,color_transfer:stream_tags=DURATION:format=duration",
            "-of", "json", file));
        var stream = json.RootElement.GetProperty("streams")[0];

        string Get(string key, string fallback) =>
            stream.TryGetProperty(key, out var value) && value.GetString() is { } s && s is not ("unknown" or "N/A") ? s : fallback;

        // MP4 keeps the picture's own length on the stream, MKV in a tag; the container length can include longer audio.
        var duration = Get("duration", "") is { Length: > 0 } d ? double.Parse(d)
            : stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("DURATION", out var tag)
                ? TimeSpan.Parse(tag.GetString()![..16]).TotalSeconds
                : double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!);

        return new VideoInfo(stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32(),
            ParseRate(Get("sample_aspect_ratio", "1:1").Replace(':', '/')), Get("r_frame_rate", "25/1"), duration,
            Get("color_space", "smpte170m"), Get("color_primaries", "smpte170m"), Get("color_transfer", "bt709"));
    }

    private static int CountFrames(string file) => int.Parse(Tool.Run("ffprobe", ".", "-v", "error", "-count_packets",
        "-select_streams", "v:0", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", file).Trim().TrimEnd(','));

    private static double ParseRate(string rate)
    {
        var parts = rate.Split('/');
        return double.Parse(parts[0]) / (parts.Length > 1 ? double.Parse(parts[1]) : 1);
    }

    private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
}

public sealed record VideoInfo(int Width, int Height, double PixelAspect, string FrameRate, double Duration,
    string ColorSpace, string Primaries, string Transfer);
