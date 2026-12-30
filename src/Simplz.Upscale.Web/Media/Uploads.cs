using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Media;

/// <summary>Uploads arrive in pieces, so large files survive a dropped connection.</summary>
public static class Uploads
{
    public const int PartSize = 16 * 1024 * 1024;

    public sealed record Start(string FileName, long Size);

    public static void MapUploads(this WebApplication app)
    {
        var api = app.MapGroup("/api/uploads").RequireAuthorization().AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (Exception e) when (e is Amazon.Runtime.AmazonServiceException or HttpRequestException)
            {
                app.Logger.LogWarning("Storage refused an upload: {Message}", e.Message);
                return Results.Text("The storage did not accept the file. If you use your own, check it on the Account page.", statusCode: StatusCodes.Status502BadGateway);
            }
        });
        api.MapPost("", Begin);
        api.MapPut("{id:guid}/parts/{number:int}", Part).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(PartSize));
        api.MapPost("{id:guid}/complete", Complete);
    }

    public static int PartCount(long size) => (int)((size + PartSize - 1) / PartSize);

    private static async Task<IResult> Begin(Start start, ClaimsPrincipal user, AppDb db, Credits credits, Stores stores, IConfiguration config, CancellationToken ct)
    {
        var limit = config.GetValue("MaxUploadGB", 20L) * 1024 * 1024 * 1024;
        var name = Path.GetFileName(start.FileName ?? "").Trim();
        if (name.Length is 0 or > 200) return Results.BadRequest("The file needs a name of at most 200 characters.");
        if (start.Size <= 0 || start.Size > limit) return Results.BadRequest($"The file is empty or larger than {limit >> 30} GB.");

        // Picking the same file again continues where it stopped.
        var owner = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
        // One new upload at a time for each account, so that several at once cannot pass the storage limit together.
        await using var change = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(7203, hashtext({owner}))", ct);
        var video = await db.Videos.Include(v => v.Parts).FirstOrDefaultAsync(v =>
            v.OwnerId == owner && v.Status == VideoStatus.Uploading && v.SourceId == null && v.FileName == name && v.Size == start.Size, ct);
        if (video is null)
        {
            video = new Video
            {
                Id = Guid.NewGuid(), OwnerId = owner, FileName = name, Title = Path.GetFileNameWithoutExtension(name), Size = start.Size,
                StorageId = await Stores.CurrentAsync(db, owner, ct), StreamKey = RandomNumberGenerator.GetBytes(16), Created = DateTimeOffset.UtcNow
            };
            if (video.StorageId is null && await credits.SpaceAsync(owner, ct) is var space && !space.Fits(start.Size))
                return Results.BadRequest($"This would go over your {space.LimitGB} GB of storage. Get more or connect your own storage on the Account page, or delete something.");
            video.UploadHandle = await (await stores.OfAsync(video, ct)).BeginUploadAsync(video.OriginalPath, ct);
            await Library.ReadTitleAsync(db, video, ct);
            db.Videos.Add(video);
            await db.SaveChangesAsync(ct);
            await change.CommitAsync(ct);
        }
        return Results.Ok(new { video.Id, PartSize, Parts = PartCount(video.Size), Have = video.Parts.Select(p => p.Number) });
    }

    private static Task<Video?> Mine(AppDb db, Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        var owner = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return db.Videos.FirstOrDefaultAsync(v => v.Id == id && v.OwnerId == owner && v.Status == VideoStatus.Uploading, ct);
    }

    private static async Task<IResult> Part(Guid id, int number, HttpRequest request, ClaimsPrincipal user, AppDb db, Stores stores, CancellationToken ct)
    {
        return await Mine(db, id, user, ct) is { } video ? await SavePartAsync(video, number, request, db, stores, ct) : Results.NotFound();
    }

    public static async Task<IResult> SavePartAsync(Video video, int number, HttpRequest request, AppDb db, Stores stores, CancellationToken ct)
    {
        var count = PartCount(video.Size);
        if (number < 1 || number > count) return Results.BadRequest("No such part.");

        var expected = number < count ? PartSize : video.Size - (long)PartSize * (count - 1);
        if (request.ContentLength != expected) return Results.BadRequest($"Part {number} must be {expected} bytes.");
        using var data = new MemoryStream((int)expected);
        await request.Body.CopyToAsync(data, ct);
        if (data.Length != expected) return Results.BadRequest("The part arrived incomplete.");
        data.Position = 0;

        var tag = await (await stores.OfAsync(video, ct)).UploadPartAsync(video.OriginalPath, video.UploadHandle, number, data, ct);
        await db.Parts.Where(p => p.VideoId == video.Id && p.Number == number).ExecuteDeleteAsync(ct);
        db.Parts.Add(new VideoPart { VideoId = video.Id, Number = number, Tag = tag });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Complete(Guid id, ClaimsPrincipal user, AppDb db, Stores stores, Processor processor, CancellationToken ct)
    {
        return await Mine(db, id, user, ct) is { } video ? await FinishAsync(video, db, stores, processor, ct) : Results.NotFound();
    }

    public static async Task<IResult> FinishAsync(Video video, AppDb db, Stores stores, Processor processor, CancellationToken ct)
    {
        var parts = await db.Parts.Where(p => p.VideoId == video.Id).OrderBy(p => p.Number).ToListAsync(ct);
        if (parts.Count != PartCount(video.Size)) return Results.Conflict("Some parts are still missing.");

        await (await stores.OfAsync(video, ct)).CompleteUploadAsync(video.OriginalPath, video.UploadHandle, [.. parts.Select(p => (p.Number, p.Tag))], ct);
        video.Status = VideoStatus.Queued;
        db.Parts.RemoveRange(parts);
        await db.SaveChangesAsync(ct);
        processor.Wake();
        return Results.Ok(new { video.Id });
    }
}
