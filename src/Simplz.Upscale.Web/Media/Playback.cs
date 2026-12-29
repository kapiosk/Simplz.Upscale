using System.Text.RegularExpressions;
using Microsoft.Net.Http.Headers;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Media;

public static partial class Playback
{
    [GeneratedRegex(@"^seg_\d{5}\.ts$")]
    private static partial Regex Segment { get; }

    public static void MapPlayback(this WebApplication app)
    {
        app.MapGet("/media/{ticket}/download", Download);
        app.MapGet("/media/{ticket}/{file}", Stream);
    }

    private static async Task<IResult> Stream(string ticket, string file, HttpContext http, Access access, Stores stores, SiteAddress address, CancellationToken ct)
    {
        var type = file switch
        {
            "index.m3u8" => "application/vnd.apple.mpegurl",
            "poster.jpg" => "image/jpeg",
            "key" => "application/octet-stream",
            _ when Segment.IsMatch(file) => "application/octet-stream", // encrypted, so not a playable type
            _ => null
        };
        if (type is null) return Results.NotFound();
        if (file != "poster.jpg" && !address.CanSendVideo(http.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (await access.OpenAsync(http, ticket, download: false) is not { Status: VideoStatus.Ready } video) return Results.NotFound();

        http.Response.Headers.CacheControl = "no-store";
        if (file == "key") return Results.Bytes(video.StreamKey, type);
        return await (await stores.OfAsync(video, ct)).OpenAsync(video.StreamPath + file, 0, null, ct) is { } data ? Results.Stream(data, type) : Results.NotFound();
    }

    /// <summary>Sends the original file. Supports ranges so a large download can be resumed.</summary>
    private static async Task Download(string ticket, HttpContext http, Access access, Stores stores, SiteAddress address, CancellationToken ct)
    {
        if (!address.CanSendVideo(http.Request))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        var video = await access.OpenAsync(http, ticket, download: true);
        if (video is null or { Status: VideoStatus.Uploading })
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        long from = 0, to = video.Size - 1;
        if (http.Request.GetTypedHeaders().Range is { Ranges: { Count: 1 } ranges, Unit.Value: "bytes" })
        {
            var range = ranges.First();
            if (range.From is { } f) (from, to) = (f, Math.Min(range.To ?? to, to));
            else if (range.To is { } last) from = Math.Max(0, video.Size - last);
            if (from > to)
            {
                http.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                http.Response.Headers.ContentRange = $"bytes */{video.Size}";
                return;
            }
            http.Response.StatusCode = StatusCodes.Status206PartialContent;
            http.Response.Headers.ContentRange = $"bytes {from}-{to}/{video.Size}";
        }

        var length = to - from + 1;
        await using var data = await (await stores.OfAsync(video, ct)).OpenAsync(video.OriginalPath, from, length, ct) ?? throw new FileNotFoundException("Original missing", video.OriginalPath);
        var name = new ContentDispositionHeaderValue("attachment");
        name.SetHttpFileName(video.FileName);
        http.Response.Headers.ContentDisposition = name.ToString();
        http.Response.Headers.AcceptRanges = "bytes";
        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentType = "application/octet-stream";
        http.Response.ContentLength = length;
        await data.CopyToAsync(http.Response.Body, ct);
    }
}
