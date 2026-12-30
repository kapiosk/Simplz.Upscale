using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Cars;

/// <summary>A video file on disk, with what is needed to read frames from it.</summary>
public sealed record Clip(string File, int Width, int Height, int RateUp, int RateDown, double Duration, bool Is360, bool HasSound, string Colours)
{
    public double Rate => (double)RateUp / RateDown;
    public string RateText => $"{RateUp}/{RateDown}";

    public static async Task<Clip> ReadAsync(string file, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(await Processor.RunAsync("ffprobe", ["-v", "error", .. Processor.SafeInput, "-show_entries",
            "stream=codec_type,width,height,r_frame_rate,avg_frame_rate,color_space:stream_disposition=attached_pic:stream_side_data=rotation,projection:format=duration", "-of", "json", file], ct));
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToList();
        var video = streams.First(s => s.GetProperty("codec_type").GetString() == "video" && s.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 0);
        var side = video.TryGetProperty("side_data_list", out var list) ? list.EnumerateArray().ToList() : [];
        var turned = side.Any(s => s.TryGetProperty("rotation", out var r) && Math.Abs(r.GetInt32()) % 180 == 90);
        int w = video.GetProperty("width").GetInt32(), h = video.GetProperty("height").GetInt32();
        var (up, down) = PickRate(video.GetProperty("r_frame_rate").GetString()!, video.GetProperty("avg_frame_rate").GetString()!);
        // HD video without a label is nearly always BT.709, while FFmpeg would take it for BT.601.
        var unknown = !video.TryGetProperty("color_space", out var space) || space.GetString() is "unknown" or null;
        return new Clip(file, turned ? h : w, turned ? w : h, up, down,
            double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture),
            side.Any(s => s.TryGetProperty("projection", out var p) && p.GetString() == "equirectangular"),
            streams.Any(s => s.GetProperty("codec_type").GetString() == "audio"), unknown && Math.Min(w, h) >= 720 ? "setparams=colorspace=bt709," : "");
    }

    /// <summary>The exact rate of a steady recording, or a round one for a phone's uneven recording. Never above 60.</summary>
    internal static (int Up, int Down) PickRate(string exact, string average)
    {
        static (int, int) Parse(string t) => t.Split('/') is [var a, var b] ? (int.Parse(a, CultureInfo.InvariantCulture), int.Parse(b, CultureInfo.InvariantCulture)) : (0, 0);
        var (up, down) = Parse(exact);
        var (aUp, aDown) = Parse(average);
        var mean = aDown > 0 ? (double)aUp / aDown : 0;
        if (down <= 0 || up <= 0 || (mean > 0 && Math.Abs((double)up / down / mean - 1) > 0.01)) (up, down) = (Math.Max(1, (int)Math.Round(mean > 0 ? mean : 25)), 1);
        while (up > 60 * down) down *= 2;
        return (up, down);
    }

    public static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>Raw frames out of FFmpeg, one at a time.</summary>
public sealed class FrameReader : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _error;

    public FrameReader(params string[] args)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in (string[])["-v", "error", "-nostdin", .. args, "-f", "rawvideo", "-"]) info.ArgumentList.Add(arg);
        _process = Process.Start(info)!;
        _error = _process.StandardError.ReadToEndAsync();
    }

    /// <summary>Fills the buffer with the next frame, or returns false after the last one.</summary>
    public async Task<bool> NextAsync(byte[] frame, CancellationToken ct)
    {
        if (await _process.StandardOutput.BaseStream.ReadAtLeastAsync(frame, frame.Length, throwOnEndOfStream: false, ct) == frame.Length) return true;
        await _process.WaitForExitAsync(ct);
        return _process.ExitCode == 0 ? false : throw new InvalidOperationException("ffmpeg could not read the video: " + (await _error).Trim());
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited) _process.Kill(true);
        await _error;
        _process.Dispose();
    }
}

/// <summary>Raw frames into FFmpeg, one at a time. The file is only complete after FinishAsync.</summary>
public sealed class FrameWriter : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _error;
    public int Count { get; private set; }

    public FrameWriter(int width, int height, string rate, params string[] args)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var arg in (string[])["-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{width}x{height}", "-r", rate, "-i", "-", .. args]) info.ArgumentList.Add(arg);
        _process = Process.Start(info)!;
        _error = _process.StandardError.ReadToEndAsync();
    }

    public async Task WriteAsync(byte[] frame, CancellationToken ct)
    {
        try { await _process.StandardInput.BaseStream.WriteAsync(frame, ct); }
        catch (IOException) { throw new InvalidOperationException("ffmpeg stopped: " + (await _error).Trim()); }
        Count++;
    }

    public async Task FinishAsync(CancellationToken ct)
    {
        _process.StandardInput.Close();
        await _process.WaitForExitAsync(ct);
        if (_process.ExitCode != 0) throw new InvalidOperationException("ffmpeg could not write the video: " + (await _error).Trim());
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited) _process.Kill(true);
        await _error;
        _process.Dispose();
    }

    public static async Task SaveJpegAsync(byte[] rgb, int width, int height, string file, CancellationToken ct)
    {
        await using var writer = new FrameWriter(width, height, "1", "-frames:v", "1", "-update", "1", "-q:v", "3", file);
        await writer.WriteAsync(rgb, ct);
        await writer.FinishAsync(ct);
    }
}
