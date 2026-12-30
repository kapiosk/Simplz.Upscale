using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Media;

/// <summary>Turns each upload into an encrypted streaming copy, one video at a time.</summary>
public sealed class Processor(IServiceScopeFactory scopes, Stores stores, IConfiguration config, ILogger<Processor> log) : BackgroundService
{
    // Uploads are untrusted: these limits stop a crafted "video" from making FFmpeg read other files or addresses.
    internal static readonly string[] SafeInput =
        ["-protocol_whitelist", "file", "-format_whitelist", "mov,matroska,webm,avi,mpegts,mpeg,mpegvideo,flv,asf,ogg,dv,mxf"];

    private readonly SemaphoreSlim _signal = new(0);
    private readonly string _work = config["WorkFolder"] ?? Path.Combine(Path.GetTempPath(), "simplz-upscale");

    public void Wake() => _signal.Release();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            // A restart interrupts the video being processed; start it again.
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            await db.Videos.Where(v => v.Status == VideoStatus.Processing)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, VideoStatus.Queued), ct);
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                while (await ProcessNextAsync(ct)) { }
                await RemoveAbandonedUploadsAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Video processing stopped; trying again in a minute");
            }
            await _signal.WaitAsync(TimeSpan.FromMinutes(1), ct);
        }
    }

    private async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var video = await db.Videos.Where(v => v.Status == VideoStatus.Queued).OrderBy(v => v.Created).FirstOrDefaultAsync(ct);
        if (video is null) return false;

        video.Status = VideoStatus.Processing;
        await db.SaveChangesAsync(ct);
        var folder = Path.Combine(_work, video.Id.ToString("N"));
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            await BuildStreamAsync(video, folder, ct);
            video.Status = VideoStatus.Ready;
            video.Error = null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Could not process video {Id}", video.Id);
            video.Status = VideoStatus.Failed;
            video.Error = e is BadVideoException ? e.Message : e is Amazon.Runtime.AmazonServiceException or HttpRequestException && video.StorageId is not null
                ? "Your own storage did not answer or refused the files. Check it on the Account page, then upload the video again." : "Something went wrong while preparing this video.";
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        // The owner may have deleted it meanwhile; then remove what was just stored.
        if (!await db.Videos.AnyAsync(v => v.Id == video.Id, ct)) await (await stores.OfAsync(video, ct)).DeleteFolderAsync(video.Folder, ct);
        else await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task BuildStreamAsync(Video video, string folder, CancellationToken ct)
    {
        var source = Path.Combine(folder, "source");
        var store = await stores.OfAsync(video, ct);
        await using (var input = await store.OpenAsync(video.OriginalPath, 0, null, ct) ?? throw new BadVideoException("The uploaded file is missing."))
        await using (var output = File.Create(source))
            await input.CopyToAsync(output, ct);

        var copyVideo = await ProbeAsync(video, source, ct);

        var stream = Directory.CreateDirectory(Path.Combine(folder, "stream")).FullName;
        var keyFile = Path.Combine(folder, "stream.key");
        await File.WriteAllBytesAsync(keyFile, video.StreamKey, ct);
        // First line: the key's address as the player sees it, relative to the playlist. Second: where FFmpeg finds it.
        await File.WriteAllLinesAsync(Path.Combine(folder, "key.info"), ["key", keyFile], ct);

        string[] picture = copyVideo
            ? ["-c:v", "copy"]
            : ["-vf", "scale='min(1920,iw)':'min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p",
               "-c:v", "libx264", "-preset", "veryfast", "-crf", "21", "-force_key_frames", "expr:gte(t,n_forced*6)"];
        await RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", .. SafeInput, "-i", source,
            "-map", "0:V:0", "-map", "0:a:0?", "-sn", "-dn", "-map_metadata", "-1", .. picture, "-c:a", "aac", "-b:a", "160k", "-ac", "2",
            "-f", "hls", "-hls_time", "6", "-hls_playlist_type", "vod", "-hls_key_info_file", Path.Combine(folder, "key.info"),
            "-hls_segment_filename", Path.Combine(stream, "seg_%05d.ts"), Path.Combine(stream, "index.m3u8")], ct);

        var at = (video.Duration * 0.2).ToString("F2", CultureInfo.InvariantCulture);
        await RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", .. SafeInput, "-ss", at, "-i", source, "-map", "0:V:0", "-frames:v", "1",
            "-vf", "scale=640:-2", "-q:v", "4", Path.Combine(stream, "poster.jpg")], ct);

        await Parallel.ForEachAsync(Directory.GetFiles(stream), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (file, token) => await store.PutFileAsync(video.StreamPath + Path.GetFileName(file), file, token));
    }

    /// <summary>Reads size and length, and says whether browsers can play the picture as it is.</summary>
    private static async Task<bool> ProbeAsync(Video video, string source, CancellationToken ct)
    {
        string text;
        try
        {
            text = await RunAsync("ffprobe", ["-v", "error", .. SafeInput, "-select_streams", "V:0", "-show_entries",
                "stream=codec_name,pix_fmt,width,height,sample_aspect_ratio:stream_side_data=rotation,projection:format=duration,bit_rate", "-of", "json", source], ct);
        }
        catch (InvalidOperationException e)
        {
            throw new BadVideoException("This file is not a video format the app can read.", e);
        }

        using var json = JsonDocument.Parse(text);
        if (!json.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
            throw new BadVideoException("This file has no picture in it.");
        var stream = streams[0];
        var format = json.RootElement.GetProperty("format");
        double Number(string key) => format.TryGetProperty(key, out var v) && double.TryParse(v.GetString(), CultureInfo.InvariantCulture, out var n) ? n : 0;
        string? Text(string key) => stream.TryGetProperty(key, out var v) ? v.GetString() : null;

        video.Duration = Number("duration");
        video.Width = stream.GetProperty("width").GetInt32();
        video.Height = stream.GetProperty("height").GetInt32();
        video.Is360 = stream.TryGetProperty("side_data_list", out var data) && data.EnumerateArray().Any(s => s.TryGetProperty("projection", out var p) && p.GetString() == "equirectangular");
        var rotated = stream.TryGetProperty("side_data_list", out var side) && side.EnumerateArray().Any(s => s.TryGetProperty("rotation", out _));
        return Text("codec_name") == "h264" && Text("pix_fmt") == "yuv420p" && !rotated && Number("bit_rate") is > 0 and < 12_000_000;
    }

    private async Task RemoveAbandonedUploadsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var limit = DateTimeOffset.UtcNow.AddDays(-3);
        foreach (var video in await db.Videos.Where(v => v.Status == VideoStatus.Uploading && v.Created < limit).ToListAsync(ct))
        {
            try { await (await stores.OfAsync(video, ct)).AbortUploadAsync(video.OriginalPath, video.UploadHandle, ct); }
            catch (Exception e) when (e is not OperationCanceledException && video.StorageId is not null)
            {
                // An account's own storage may be gone for good; its leftovers are then not ours to clean.
                log.LogWarning("Could not clean up upload {Id}: {Message}", video.Id, e.Message);
            }
            db.Videos.Remove(video);
            await db.SaveChangesAsync(ct);
        }
    }

    internal static async Task<string> RunAsync(string program, string[] args, CancellationToken ct)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {program}");
        try
        {
            var error = process.StandardError.ReadToEndAsync(ct);
            var output = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? output : throw new InvalidOperationException($"{program} failed: {(await error).Trim()}");
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
    }

    private sealed class BadVideoException(string message, Exception? inner = null) : Exception(message, inner);
}
