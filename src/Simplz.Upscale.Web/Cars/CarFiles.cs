using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Cars;

/// <summary>Pictures and shots for the page about passing cars. Only the owner gets them: some show plates that are not blurred.</summary>
public static partial class CarFiles
{
    [GeneratedRegex(@"^(road|shot-\d{1,6}|plate-\d{1,6}-\d{1,6})\.jpg$|^clip-\d{1,6}\.mp4$")]
    private static partial Regex Known { get; }

    public static void MapCars(this WebApplication app) => app.MapGet("/cars/{id:guid}/{file}", async (Guid id, string file, HttpContext http, AppDb db, Stores stores, SiteAddress address, CancellationToken ct) =>
    {
        if (!Known.IsMatch(file)) return Results.NotFound();
        var isVideo = file.EndsWith(".mp4", StringComparison.Ordinal);
        if (isVideo && !address.CanStream(http.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var me = Access.UserId(http.User);
        if (await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.OwnerId == me, ct) is not { } video ||
            await (await stores.OfAsync(video, ct)).OpenAsync($"{video.Folder}cars/{file}", 0, null, ct) is not { } data) return Results.NotFound();
        http.Response.Headers.CacheControl = "no-store";
        if (!isVideo) return Results.Stream(data, "image/jpeg");
        // Phones ask for a few bytes at a time. A shot is only a few seconds long, so it fits in memory.
        await using (data)
        {
            var memory = new MemoryStream();
            await data.CopyToAsync(memory, ct);
            memory.Position = 0;
            return Results.Stream(memory, "video/mp4", enableRangeProcessing: true);
        }
    }).RequireAuthorization();
}
