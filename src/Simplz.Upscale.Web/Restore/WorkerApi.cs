using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Restore;

/// <summary>Remembers when the worker last called, for the pages.</summary>
public sealed class WorkerState
{
    public DateTimeOffset LastSeen { get; set; }
    public bool PreviewsOnly { get; set; }

    /// <summary>A job waits for a newer worker program, because this one would silently leave out some of its settings.</summary>
    public bool IsOutdated { get; set; }
    /// <summary>The worker can reach the sharpener, which redraws fine detail.</summary>
    public bool HasSharpener { get; set; }

    /// <summary>A job waits for the sharpener.</summary>
    public bool NeedsSharpener { get; set; }
    public bool IsConnected => DateTimeOffset.UtcNow - LastSeen < TimeSpan.FromSeconds(60);
}

/// <summary>
/// The worker runs on a computer with a graphics card and calls in here for work, so that computer needs no open
/// ports. It proves itself with a shared token and can only reach videos that have a running job.
/// </summary>
public static class WorkerApi
{
    public const double PreviewSeconds = 10;
    private static readonly TimeSpan Lost = TimeSpan.FromMinutes(5);

    /// <summary>Unfinished: jobs this worker began and is not working on now, for example after its computer restarted.</summary>
    public sealed record Ask(bool PreviewsOnly, Guid[]? Unfinished = null, int Version = 1, bool Sharpener = false);
    public sealed record Work(Guid Id, long Size, int Width, int Height, RestoreSettings Settings, double? Start, double? Duration);
    public sealed record Progress(int Percent, string Stage);
    public sealed record ResultStart(long Size);
    public sealed record Failure(string Message);

    public static void MapWorker(this WebApplication app)
    {
        var token = Encoding.UTF8.GetBytes(app.Configuration["WorkerToken"] ?? "");
        if (token.Length == 0) return;
        if (token.Length < 20) throw new InvalidOperationException("WorkerToken must have at least 20 characters.");

        var api = app.MapGroup("/api/worker").AddEndpointFilter(async (context, next) =>
        {
            var sent = context.HttpContext.Request.Headers.Authorization.ToString();
            if (!sent.StartsWith("Bearer ") || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent[7..]), token))
                return Results.Unauthorized();
            context.HttpContext.RequestServices.GetRequiredService<WorkerState>().LastSeen = DateTimeOffset.UtcNow;
            return await next(context);
        });
        api.MapPost("next", Next);
        api.MapGet("{id:guid}/source", Source);
        api.MapPost("{id:guid}/progress", Report);
        api.MapPost("{id:guid}/result", BeginResult);
        api.MapPut("{id:guid}/result/{number:int}", ResultPart).WithMetadata(new RequestSizeLimitAttribute(Uploads.PartSize));
        api.MapPost("{id:guid}/done", Done);
        api.MapPost("{id:guid}/fail", Fail);
    }

    private static async Task<IResult> Next(Ask ask, AppDb db, Credits credits, WorkerState state, CancellationToken ct)
    {
        state.PreviewsOnly = ask.PreviewsOnly;
        state.HasSharpener = ask.Sharpener;
        var now = DateTimeOffset.UtcNow;

        // A job whose worker went silent goes back in the queue; the worker continues from its finished pieces.
        var unfinished = ask.Unfinished ?? [];
        await db.Jobs.Where(j => j.Status == RestoreStatus.Running && (j.LastSeen < now - Lost || unfinished.Contains(j.Id)))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, RestoreStatus.Queued), ct);

        var stopped = new HashSet<string>();
        var notYet = new HashSet<Guid>();
        state.IsOutdated = state.NeedsSharpener = false;
        while (true)
        {
            // Previews first: someone is waiting for them. Then whole videos that were interrupted. After that, accounts
            // take turns: whoever had a video started longest ago is next.
            var job = await db.Jobs.AsNoTracking().Include(j => j.Video)
                .Where(j => j.Status == RestoreStatus.Queued && (!ask.PreviewsOnly || j.PreviewAt != null) &&
                    !notYet.Contains(j.Id) && !stopped.Contains(j.Video!.OwnerId) && (j.Video.Owner!.LockoutEnd == null || j.Video.Owner!.LockoutEnd < AppUser.SuspendedUntil))
                .OrderBy(j => j.PreviewAt == null).ThenBy(j => j.Started == null)
                .ThenBy(j => db.Jobs.Where(o => o.Video!.OwnerId == j.Video!.OwnerId && o.PreviewAt == null).Max(o => o.Started) ?? DateTimeOffset.UnixEpoch)
                .ThenBy(j => j.Created).FirstOrDefaultAsync(ct);
            if (job is null) return Results.NoContent();
            if (job.Settings.WorkerVersion > ask.Version)
            {
                state.IsOutdated = true;
                notYet.Add(job.Id);
                continue;
            }
            if (job.Settings.Redraw && !ask.Sharpener)
            {
                state.NeedsSharpener = true;
                notYet.Add(job.Id);
                continue;
            }
            if (!(await credits.BalanceAsync(job.Video!.OwnerId, ct)).CanStart)
            {
                stopped.Add(job.Video.OwnerId); // their jobs wait until they have minutes again
                continue;
            }

            var claimed = await db.Jobs.Where(j => j.Id == job.Id && j.Status == RestoreStatus.Queued).ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, RestoreStatus.Running).SetProperty(j => j.Stage, "Starting")
                .SetProperty(j => j.Started, j => j.Started ?? now).SetProperty(j => j.LastSeen, now), ct);
            if (claimed == 0) continue;

            var video = job.Video!;
            return Results.Ok(new Work(job.Id, video.Size, video.Width, video.Height, job.Settings, job.PreviewAt,
                job.PreviewAt is null ? null : Math.Min(PreviewSeconds, video.Duration)));
        }
    }

    private static Task<RestoreJob?> Running(AppDb db, Guid id, CancellationToken ct) =>
        db.Jobs.Include(j => j.Video).Include(j => j.Result).FirstOrDefaultAsync(j => j.Id == id && j.Status == RestoreStatus.Running, ct);

    private static async Task<IResult> Source(Guid id, AppDb db, Stores stores, CancellationToken ct) =>
        await Running(db, id, ct) is { } job && await (await stores.OfAsync(job.Video!, ct)).OpenAsync(job.Video!.OriginalPath, 0, null, ct) is { } data
            ? Results.Stream(data, "application/octet-stream") : Results.NotFound();

    /// <summary>Answers 404 once the job was cancelled or its video deleted, which tells the worker to stop.</summary>
    private static async Task<IResult> Report(Guid id, Progress progress, AppDb db, CancellationToken ct)
    {
        var stage = progress.Stage.Length > 100 ? progress.Stage[..100] : progress.Stage;
        // Time counts only between calls, so a computer that was off costs nothing.
        var now = DateTimeOffset.UtcNow;
        var last = await db.Jobs.Where(j => j.Id == id && j.Status == RestoreStatus.Running).Select(j => j.LastSeen).FirstOrDefaultAsync(ct);
        var spent = last is { } seen ? Math.Clamp((now - seen).TotalSeconds, 0, 30) : 0;
        // "Queued" happens when the worker was silent for a while and came back before anyone took the job.
        var updated = await db.Jobs.Where(j => j.Id == id && (j.Status == RestoreStatus.Running || j.Status == RestoreStatus.Queued))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Percent, Math.Clamp(progress.Percent, 0, 100)).SetProperty(j => j.Stage, stage)
                .SetProperty(j => j.Status, RestoreStatus.Running).SetProperty(j => j.LastSeen, now).SetProperty(j => j.Seconds, j => j.Seconds + spent), ct);
        return updated == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static async Task<IResult> BeginResult(Guid id, ResultStart start, AppDb db, Stores stores, CancellationToken ct)
    {
        if (await Running(db, id, ct) is not { } job) return Results.NotFound();
        if (start.Size <= 0) return Results.BadRequest("Empty result.");
        if (job.Result is not { } video || video.Size != start.Size || video.Status != VideoStatus.Uploading)
        {
            var source = job.Video!;
            var preview = job.PreviewAt is not null;
            // A second restoration of the same video gets a number, so the two can be told apart.
            var earlier = preview ? 0 : await db.Videos.CountAsync(v => v.SourceId == source.Id && !v.IsPreview, ct);
            var kind = preview ? "preview" : earlier == 0 ? "restored" : $"restored {earlier + 1}";
            video = new Video
            {
                Id = Guid.NewGuid(), OwnerId = source.OwnerId, SourceId = source.Id, IsPreview = preview, Size = start.Size,
                Title = $"{source.Title[..Math.Min(source.Title.Length, 185)]} ({kind})",
                FileName = $"{Path.GetFileNameWithoutExtension(source.FileName)}.{kind}.mkv",
                Taken = source.Taken, LookedAt = source.LookedAt, Tags = preview ? [] : [.. (await db.Tags.AsNoTracking().Where(t => t.VideoId == source.Id).ToListAsync(ct)).Select(t => new VideoTag { Kind = t.Kind, Name = t.Name })],
                StorageId = await Stores.CurrentAsync(db, source.OwnerId, ct), StreamKey = RandomNumberGenerator.GetBytes(16), Created = DateTimeOffset.UtcNow
            };
            video.UploadHandle = await (await stores.OfAsync(video, ct)).BeginUploadAsync(video.OriginalPath, ct);
            db.Videos.Add(video);
            job.ResultId = video.Id;
            await db.SaveChangesAsync(ct);
        }
        var have = await db.Parts.Where(p => p.VideoId == video.Id).Select(p => p.Number).ToListAsync(ct);
        return Results.Ok(new { Uploads.PartSize, Parts = Uploads.PartCount(video.Size), Have = have });
    }

    private static async Task<IResult> ResultPart(Guid id, int number, HttpRequest request, AppDb db, Stores stores, CancellationToken ct) =>
        await Running(db, id, ct) is { Result: { Status: VideoStatus.Uploading } video }
            ? await Uploads.SavePartAsync(video, number, request, db, stores, ct) : Results.NotFound();

    private static async Task<IResult> Done(Guid id, AppDb db, Credits credits, Stores stores, Processor processor, CancellationToken ct)
    {
        if (await Running(db, id, ct) is not { Result: { } video } job) return Results.NotFound();
        // Repeating this call after a lost answer is fine.
        if (video.Status == VideoStatus.Uploading && await Uploads.FinishAsync(video, db, stores, processor, ct) is IStatusCodeHttpResult { StatusCode: >= 400 } problem)
            return (IResult)problem;
        (job.Status, job.Percent, job.Stage, job.LastSeen) = (RestoreStatus.Done, 100, "", DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        await credits.SettleAsync(id, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Fail(Guid id, Failure failure, AppDb db, Credits credits, ILogger<WorkerState> log, CancellationToken ct)
    {
        if (await Running(db, id, ct) is not { } job) return Results.NotFound();
        log.LogWarning("Restoration {Id} failed: {Message}", id, failure.Message);
        (job.Status, job.LastSeen) = (RestoreStatus.Failed, DateTimeOffset.UtcNow);
        job.Error = failure.Message.Length > 300 ? failure.Message[..300] : failure.Message;
        await db.SaveChangesAsync(ct);
        await credits.SettleAsync(id, ct);
        return Results.NoContent();
    }
}
