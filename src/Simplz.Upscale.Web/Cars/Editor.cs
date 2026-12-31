using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;
using Simplz.Upscale.Web.Timelines;

namespace Simplz.Upscale.Web.Cars;

/// <summary>Does the work on projects, clips, 360 videos and passing cars, one at a time. Originals are only read; results are new videos.</summary>
public sealed partial class Editor(IServiceScopeFactory scopes, Stores stores, Processor processor, IConfiguration config, ILogger<Editor> log) : BackgroundService
{
    private const int ThumbWidth = 550, ThumbHeight = 240, CropWidth = 320, CropHeight = 192, MaxWaiting = 10;
    private static readonly TimeSpan KeepSource = TimeSpan.FromMinutes(30);

    private readonly SemaphoreSlim _signal = new(0);
    private readonly string _work = Path.Combine(config["WorkFolder"] ?? Path.Combine(Path.GetTempPath(), "simplz-upscale"), "edit");
    private readonly int _threads = int.TryParse(config["EditThreads"], out var t) && t > 0 ? t : Math.Max(1, Environment.ProcessorCount / 2);
    private DateTime _lastUse;

    private sealed class CancelledException : Exception;

    private sealed record Found(List<List<Box>> Plates, List<List<Box>> Late);

    // ---------------------------------------------------------------- what the pages use

    public static Task<EditJob?> OpenJobAsync(AppDb db, Guid video, CancellationToken ct = default) => db.Edits.AsNoTracking().Where(j => j.VideoId == video && j.ProjectId == null)
        .OrderByDescending(j => j.Status == RestoreStatus.Queued || j.Status == RestoreStatus.Running).ThenByDescending(j => j.Created).FirstOrDefaultAsync(ct);

    public async Task AddAsync(AppDb db, Credits credits, Video video, EditJob job)
    {
        if (video.Status != VideoStatus.Ready || video.IsPreview || (video.Kind != VideoKind.Video && job.Kind != EditKind.Project)) throw new Library.RuleException("This video cannot be edited.");
        if (await db.Edits.CountAsync(j => j.Video!.OwnerId == video.OwnerId && j.Status == RestoreStatus.Queued) >= MaxWaiting)
            throw new Library.RuleException("There is a lot waiting already. Let some of it finish first.");
        if (!(await credits.BalanceAsync(video.OwnerId)).CanStart) throw new Library.RuleException("You have no processing minutes left. Your monthly minutes start again on the 1st.");
        if (job.Kind is EditKind.Mark360 or EditKind.Join360 or EditKind.Export or EditKind.Clip or EditKind.Project && await Stores.CurrentAsync(db, video.OwnerId) is null && (await credits.SpaceAsync(video.OwnerId)).IsFull)
            throw new Library.RuleException("Your storage is full, so there is no room for the result.");
        (job.Id, job.VideoId, job.Created) = (Guid.NewGuid(), video.Id, DateTimeOffset.UtcNow);
        db.Edits.Add(job);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new Library.RuleException(job.ProjectId is null ? "This video is already being worked on." : "The video of this project is already being made.");
        }
        _signal.Release();
    }

    public static Task<int> CancelAsync(AppDb db, Guid video) => db.Edits.Where(j => j.VideoId == video && j.ProjectId == null && (j.Status == RestoreStatus.Queued || j.Status == RestoreStatus.Running))
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, RestoreStatus.Cancelled));

    /// <summary>Insta360 cameras save each lens in a file of its own: VID_date_time_00_number and VID_date_time_10_number.</summary>
    [GeneratedRegex(@"^(VID_\d{8}_\d{6})_(00|10)(_\d+)\.insv$", RegexOptions.IgnoreCase)]
    private static partial Regex Lens { get; }

    public static async Task<Video?> OtherLensAsync(AppDb db, Video video) => Lens.Match(video.FileName) is { Success: true } m &&
        $"{m.Groups[1].Value}_{(m.Groups[2].Value == "00" ? "10" : "00")}{m.Groups[3].Value}.insv" is var other
        ? await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.OwnerId == video.OwnerId && v.Status == VideoStatus.Ready && v.FileName.ToLower() == other.ToLower()) : null;

    public static bool IsLens(Video video) => Lens.IsMatch(video.FileName);

    // ---------------------------------------------------------------- the queue

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
        await using (var scope = scopes.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AppDb>().Edits.Where(j => j.Status == RestoreStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, RestoreStatus.Queued), ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                while (await NextAsync(ct)) { }
                if (Directory.Exists(_work) && DateTime.UtcNow - _lastUse > KeepSource) Directory.Delete(_work, true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Editing stopped; trying again in a minute");
            }
            await _signal.WaitAsync(TimeSpan.FromMinutes(1), ct);
        }
    }

    private async Task<bool> NextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var credits = scope.ServiceProvider.GetRequiredService<Credits>();
        var job = await db.Edits.Include(j => j.Video).Where(j => j.Status == RestoreStatus.Queued &&
            (j.Video!.Owner!.LockoutEnd == null || j.Video.Owner!.LockoutEnd < AppUser.SuspendedUntil)).OrderBy(j => j.Created).FirstOrDefaultAsync(ct);
        if (job is null || await db.Edits.Where(j => j.Id == job.Id && j.Status == RestoreStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, RestoreStatus.Running).SetProperty(j => j.Stage, "Starting").SetProperty(j => j.Percent, 0).SetProperty(j => j.Seconds, 0), ct) == 0) return job is not null;

        var video = job.Video!;
        var clock = Stopwatch.StartNew();
        var (status, error) = (RestoreStatus.Done, (string?)null);
        Directory.CreateDirectory(_work);
        try
        {
            await RunAsync(db, credits, job, video, ct);
        }
        catch (CancelledException) { status = RestoreStatus.Cancelled; }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            status = RestoreStatus.Failed;
            error = e is Library.RuleException or NotSupportedException ? e.Message : e is Amazon.Runtime.AmazonServiceException or HttpRequestException
                ? "The storage did not answer. Try again later." : "Something went wrong with this step. The server's log says what.";
            log.LogError(e, "Edit {Kind} of video {Id} failed", job.Kind, video.Id);
        }
        finally { _lastUse = DateTime.UtcNow; }

        db.ChangeTracker.Clear();
        await db.Edits.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Seconds, clock.Elapsed.TotalSeconds).SetProperty(j => j.Error, error).SetProperty(j => j.Ended, DateTimeOffset.UtcNow), ct);
        await db.Edits.Where(j => j.Id == job.Id && j.Status == RestoreStatus.Running).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, status).SetProperty(j => j.Percent, 100).SetProperty(j => j.Stage, ""), ct);
        if (await db.Edits.AsNoTracking().FirstOrDefaultAsync(j => j.Id == job.Id, ct) is { } ended) await credits.ChargeAsync(ended, video.OwnerId, ct);
        else await (await stores.OfAsync(video, ct)).DeleteFolderAsync(video.Folder, ct); // the video was deleted meanwhile
        return true;
    }

    private async Task RunAsync(AppDb db, Credits credits, EditJob job, Video video, CancellationToken ct)
    {
        var lastReport = 0L;
        var clock = Stopwatch.StartNew();
        async Task Report(string stage, double part)
        {
            // Without a stage it only checks, right before saving, that nobody stopped this step meanwhile.
            if (stage != "" && lastReport != 0 && Stopwatch.GetElapsedTime(lastReport) < TimeSpan.FromSeconds(2)) return;
            lastReport = Stopwatch.GetTimestamp();
            if (await db.Edits.Where(j => j.Id == job.Id && j.Status == RestoreStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Percent, j => stage == "" ? j.Percent : (int)(Math.Clamp(part, 0, 1) * 99)).SetProperty(j => j.Stage, j => stage == "" ? j.Stage : stage)
                    .SetProperty(j => j.Seconds, clock.Elapsed.TotalSeconds), ct) == 0) throw new CancelledException();
        }

        if (job.Kind is EditKind.Mark360 or EditKind.Join360) { await Make360Async(db, credits, job, video, Report, ct); return; }
        if (job.Kind is EditKind.Clip or EditKind.Project) { await RenderAsync(db, credits, job, video, Report, ct); return; }

        var project = await db.Cars.FirstOrDefaultAsync(p => p.VideoId == video.Id, ct);
        if (project is null && job.Kind != EditKind.Scan) throw new Library.RuleException("Look for movement first.");
        switch (job.Kind)
        {
            case EditKind.Scan: await ScanAsync(db, project, video, Report, ct); break;
            case EditKind.Find: await FindAsync(db, project!, video, Report, ct); break;
            case EditKind.Make or EditKind.Blur: await MakeAsync(db, project!, video, job.Kind == EditKind.Blur, Report, ct); break;
            case EditKind.Export: await ExportAsync(db, credits, job, video, Report, ct); break;
        }
    }

    /// <summary>Brings the original to this disk. It stays for a while, because the next step usually needs it again.</summary>
    private async Task<string> SourceAsync(Video video, Func<string, double, Task> report, CancellationToken ct, params Guid[] keep)
    {
        var file = Path.Combine(_work, $"source-{video.Id:N}");
        if (File.Exists(file)) return file;
        foreach (var old in Directory.GetFiles(_work, "source-*").Where(f => !keep.Any(k => f.Contains(k.ToString("N"), StringComparison.Ordinal)))) File.Delete(old);
        await using (var input = await (await stores.OfAsync(video, ct)).OpenAsync(video.OriginalPath, 0, null, ct) ?? throw new Library.RuleException("The original file is missing."))
        await using (var output = File.Create(file + ".part"))
        {
            var buffer = new byte[1 << 20];
            for (int read; (read = await input.ReadAsync(buffer, ct)) > 0;)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                await report("Fetching the original", 0);
            }
        }
        File.Move(file + ".part", file);
        return file;
    }

    private async Task PutAsync(Video video, string file, string name, CancellationToken ct) => await (await stores.OfAsync(video, ct)).PutFileAsync(PathOf(video, name), file, ct);

    private static string PathOf(Video video, string name) => $"{video.Folder}cars/{name}";

    private async Task GetAsync(Video video, string name, string file, CancellationToken ct)
    {
        await using var input = await (await stores.OfAsync(video, ct)).OpenAsync(PathOf(video, name), 0, null, ct) ?? throw new Library.RuleException("A file of this shot is missing. Make the shot again.");
        await using var output = File.Create(file);
        await input.CopyToAsync(output, ct);
    }

    // ---------------------------------------------------------------- finding cars

    private async Task ScanAsync(AppDb db, CarProject? project, Video video, Func<string, double, Task> report, CancellationToken ct)
    {
        var clip = await Clip.ReadAsync(await SourceAsync(video, report, ct), ct);
        var motion = await Motion.ScanAsync(clip, _threads, part => report("Looking for movement", part), ct);
        var file = Path.Combine(_work, "motion.gz");
        motion.Save(file);
        await PutAsync(video, file, "motion.gz", ct);

        // A frame of the video with the movement over it, to choose the road on.
        int w = motion.Columns * Motion.Block, h = motion.Rows * Motion.Block;
        var picture = new byte[w * h * 3];
        await using (var reader = new FrameReader(["-ss", Clip.N(clip.Duration * 0.3), .. Processor.SafeInput, "-i", clip.File, "-map", "0:V:0", "-frames:v", "1", "-vf", $"scale={w}:{h}", "-pix_fmt", "rgb24"]))
            await reader.NextAsync(picture, ct);
        var heat = motion.Heat();
        var most = Math.Max(1e-6, heat.Max() * 0.3);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double hot = Math.Min(1, heat[y / Motion.Block * motion.Columns + x / Motion.Block] / most) * 0.7;
                var i = (y * w + x) * 3;
                (picture[i], picture[i + 1], picture[i + 2]) = ((byte)(picture[i] * (1 - hot) + 255 * hot), (byte)(picture[i + 1] * (1 - hot) + 90 * hot), (byte)(picture[i + 2] * (1 - hot)));
            }
        file = Path.Combine(_work, "road.jpg");
        await FrameWriter.SaveJpegAsync(picture, w, h, file, ct);
        await PutAsync(video, file, "road.jpg", ct);

        if (project is null) db.Cars.Add(project = new CarProject { VideoId = video.Id });
        if (project.Rows != motion.Rows || project.Columns != motion.Columns || project.Bottom == 0)
        {
            var road = motion.GuessRoad();
            (project.Rows, project.Columns, project.Top, project.Bottom, project.Left, project.Right) = (motion.Rows, motion.Columns, road.Top, road.Bottom, road.Left, road.Right);
            (project.MinTravel, project.MaxJump) = clip.Is360 ? (40, 40) : (80, 60);
        }
        await report("", 0);
        (project.Rate, project.Version) = (motion.Rate, DateTime.UtcNow.Ticks);
        await db.SaveChangesAsync(ct);
    }

    private async Task FindAsync(AppDb db, CarProject project, Video video, Func<string, double, Task> report, CancellationToken ct)
    {
        await report("Looking for cars", 0);
        Motion motion;
        await using (var data = await (await stores.OfAsync(video, ct)).OpenAsync(PathOf(video, "motion.gz"), 0, null, ct) ?? throw new Library.RuleException("Look for movement first."))
            motion = Motion.Load(data);
        var shots = Motion.Match(project.ReadShots(), motion.FindCars(new Road(project.Top, project.Bottom, project.Left, project.Right), project.MinTravel, project.MaxJump));
        if (shots.Count > 300) throw new Library.RuleException($"{shots.Count} cars were found, which cannot be right. Draw the road more tightly, or ask for more travel.");

        var clip = await Clip.ReadAsync(await SourceAsync(video, report, ct), ct);
        double w = 1920, h = Math.Round(w * clip.Height / clip.Width / 2) * 2, cw = Math.Min(w, 1100), ch = Math.Min(h, 480);
        var done = 0;
        foreach (var batch in shots.Chunk(4))
        {
            await Parallel.ForEachAsync(batch, ct, async (shot, token) =>
            {
                var at = shot.Places.MinBy(p => Math.Abs(p.At - shot.Peak * motion.Rate))!;
                double sx = w / motion.Columns, sy = h / motion.Rows;
                double x = Math.Clamp((at.Left + at.Right + 1) / 2.0 * sx - cw / 2, 0, w - cw), y = Math.Clamp((at.Top + at.Bottom + 1) / 2.0 * sy - ch / 2, 0, h - ch);
                var picture = Path.Combine(_work, $"shot-{shot.Id}.jpg");
                await Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", "-ss", Clip.N(Math.Min(shot.Peak, clip.Duration - 0.1)), .. Processor.SafeInput, "-i", clip.File, "-map", "0:V:0", "-frames:v", "1",
                    "-vf", FormattableString.Invariant($"scale={w}:{h},drawbox=x={at.Left * sx:0}:y={at.Top * sy:0}:w={(at.Right + 1 - at.Left) * sx:0}:h={(at.Bottom + 1 - at.Top) * sy:0}:color=red:t=5,crop={cw}:{ch}:{x:0}:{y:0},scale={ThumbWidth}:{ThumbHeight}:force_original_aspect_ratio=decrease"),
                    "-update", "1", "-q:v", "4", picture], token);
                await PutAsync(video, picture, $"shot-{shot.Id}.jpg", token);
                if (shot.Version == 0) shot.Version = DateTime.UtcNow.Ticks;
            });
            await report("Taking a picture of each car", (double)(done += batch.Length) / shots.Count);
        }
        await report("", 0);
        project.SaveShots(shots);
        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- shots and plates

    /// <summary>Makes the shots that are missing, or only blurs again after a person changed what to blur.</summary>
    private async Task MakeAsync(AppDb db, CarProject project, Video video, bool blurOnly, Func<string, double, Task> report, CancellationToken ct)
    {
        var shots = project.ReadShots();
        var todo = blurOnly ? shots.Where(s => s.Made && !s.Out && Changed(s)).ToList() : shots.Where(s => !s.Made && !s.Out).ToList();
        if (todo.Count == 0) return;
        var clip = blurOnly ? null : await Clip.ReadAsync(await SourceAsync(video, report, ct), ct);
        using var finder = new PlateFinder(config["PlateModel"] ?? "models/plates.onnx", _threads);
        string raw = Path.Combine(_work, "raw.mp4"), clean = Path.Combine(_work, "clean.mp4"), boxes = Path.Combine(_work, "boxes.json");
        for (var i = 0; i < todo.Count; i++)
        {
            var shot = todo[i];
            var name = $"Car {i + 1} of {todo.Count}";
            Task Step(string what, double part) => report($"{name}: {what}", (i + part) / todo.Count);
            Found found;
            if (clip is not null)
            {
                await Step("following it", 0);
                shot.Frames = await Follow.RenderAsync(clip, shot, project.Rows, project.Columns, project.Rate, raw, _threads, ct);
                found = new Found(await FindPlatesAsync(finder, raw, null, shot.Frames, part => Step("looking for plates", 0.1 + 0.4 * part), ct), []);
            }
            else
            {
                await GetAsync(video, $"raw-{shot.Id}.mp4", raw, ct);
                await GetAsync(video, $"boxes-{shot.Id}.json", boxes, ct);
                found = JsonSerializer.Deserialize<Found>(await File.ReadAllBytesAsync(boxes, ct))!;
            }
            await Step("blurring plates", clip is null ? 0.1 : 0.5);
            await BlurAsync(raw, clean, shot, found, ct);
            var late = await FindPlatesAsync(finder, raw, clean, shot.Frames, part => Step("looking once more", 0.55 + 0.4 * part), ct);
            found = found with { Late = Add(found, late) };

            var tracks = Plates.Decide(found.Plates, found.Late, shot.Fixes);
            shot.Tracks = [.. tracks.Select(t => t.Track)];
            // What only the second look found is shown as it is after blurring, to see whether it can still be read.
            await PicturesAsync(video, raw, shot, [.. shot.Tracks.Where(t => !t.Late)], ct);
            if (shot.Tracks.Exists(t => t.Late)) await PicturesAsync(video, clean, shot, [.. shot.Tracks.Where(t => t.Late)], ct);
            await File.WriteAllBytesAsync(boxes, JsonSerializer.SerializeToUtf8Bytes(found), ct);
            await PutAsync(video, boxes, $"boxes-{shot.Id}.json", ct);
            if (clip is not null) await PutAsync(video, raw, $"raw-{shot.Id}.mp4", ct);
            await PutAsync(video, clean, $"clip-{shot.Id}.mp4", ct);
            await report("", 0);
            (shot.Made, shot.Version) = (true, DateTime.UtcNow.Ticks);
            project.SaveShots(shots);
            await db.SaveChangesAsync(ct); // finished shots survive a restart
        }
    }

    /// <summary>True when what a person chose is not what the finished shot shows.</summary>
    public static bool Changed(CarShot shot) => shot.Tracks.Any(t => Wanted(shot, t) != t.Blur);

    /// <summary>Whether this will be blurred the next time, with what a person chose.</summary>
    public static bool Wanted(CarShot shot, PlateTrack t) =>
        shot.Fixes.FindLast(f => f.IsFor(t))?.Blur ?? t.Blur;

    private static string[] Read(string file) => ["-i", file, "-map", "0:v:0", "-pix_fmt", "rgb24"];

    /// <summary>
    /// Finds plates in every frame. With a blurred version, it searches that one and returns what is still readable there:
    /// not a card, and not different from the version without blur.
    /// </summary>
    private static async Task<List<List<Box>>> FindPlatesAsync(PlateFinder finder, string raw, string? clean, int frames, Func<double, Task> report, CancellationToken ct)
    {
        await using var reader = new FrameReader(Read(clean ?? raw));
        await using var before = clean is null ? null : new FrameReader(Read(raw));
        var found = new List<List<Box>>();
        for (var more = true; more;)
        {
            var batch = new List<byte[]>();
            while (batch.Count < finder.FramesAtOnce && (more = await reader.NextAsync(NewFrame(batch), ct))) { }
            if (!more) batch.RemoveAt(batch.Count - 1);
            var boxes = finder.Find([.. batch]);
            for (var i = 0; i < batch.Count; i++)
            {
                var marked = boxes[i].Where(Plates.HasPlateSize).Select(b => b with { Card = Plates.IsCard(batch[i], b) });
                if (before is not null)
                {
                    var original = new byte[batch[i].Length];
                    await before.NextAsync(original, ct);
                    marked = marked.Where(b => !b.Card && Plates.Difference(original, batch[i], b) <= 6);
                }
                found.Add([.. marked]);
            }
            await report((double)found.Count / frames);
        }
        return found.Count == frames ? found : throw new InvalidOperationException($"A shot has {found.Count} frames instead of {frames}.");

        static byte[] NewFrame(List<byte[]> batch)
        {
            var frame = new byte[Follow.Width * Follow.Height * 3];
            batch.Add(frame);
            return frame;
        }
    }

    /// <summary>Adds what the second look found, except things that are already known and were left on purpose.</summary>
    private static List<List<Box>> Add(Found found, List<List<Box>> more) => [.. more.Select((boxes, f) =>
    {
        var old = found.Late.ElementAtOrDefault(f) ?? [];
        return (List<Box>)[.. old, .. boxes.Where(m => old.Concat(found.Plates[f]).All(o => Plates.Overlap(o, m) < 0.3))];
    })];

    private async Task BlurAsync(string raw, string clean, CarShot shot, Found found, CancellationToken ct)
    {
        var areas = Plates.Areas(shot.Frames, [.. Plates.Decide(found.Plates, found.Late, shot.Fixes).Where(t => t.Track.Blur).Select(t => t.Boxes)]);
        var clip = await Clip.ReadAsync(raw, ct);
        await using var reader = new FrameReader(Read(raw));
        await using var writer = new FrameWriter(Follow.Width, Follow.Height, clip.RateText, ["-i", raw, "-map", "0:v", "-map", "1:a?", "-c:a", "copy", .. Follow.Encode(18, _threads), clean]);
        var frame = new byte[Follow.Width * Follow.Height * 3];
        while (await reader.NextAsync(frame, ct))
        {
            if (writer.Count < areas.Length) Plates.Blur(frame, areas[writer.Count]);
            await writer.WriteAsync(frame, ct);
        }
        if (writer.Count != shot.Frames) throw new InvalidOperationException($"A shot has {writer.Count} frames instead of {shot.Frames}.");
        await writer.FinishAsync(ct);
    }

    /// <summary>A close picture of each possible plate, for a person to check.</summary>
    private async Task PicturesAsync(Video video, string file, CarShot shot, List<PlateTrack> tracks, CancellationToken ct)
    {
        await using var reader = new FrameReader(Read(file));
        var frame = new byte[Follow.Width * Follow.Height * 3];
        var crop = new byte[CropWidth * CropHeight * 3];
        for (var f = 0; await reader.NextAsync(frame, ct); f++)
            foreach (var track in tracks.Where(t => t.Middle == f))
            {
                double half = Math.Clamp(3 * Math.Max(track.Box.Width, track.Box.Height), 120, 540), tall = half * CropHeight / CropWidth, scale = CropWidth / (2 * half);
                double left = Math.Clamp(track.Box.X - half, 0, Follow.Width - 2 * half), top = Math.Clamp(track.Box.Y - tall, 0, Follow.Height - 2 * tall);
                Picture.Resize(frame, Follow.Width, Follow.Height, left, top, left + 2 * half, top + 2 * tall, crop, CropWidth, CropHeight, sharp: true, _threads);
                Picture.Outline(crop, CropWidth, CropHeight, (track.Box.X0 - left) * scale, (track.Box.Y0 - top) * scale, (track.Box.X1 - left) * scale, (track.Box.Y1 - top) * scale, (255, 210, 0));
                var picture = Path.Combine(_work, "track.jpg");
                await FrameWriter.SaveJpegAsync(crop, CropWidth, CropHeight, picture, ct);
                await PutAsync(video, picture, $"plate-{shot.Id}-{track.Number}.jpg", ct);
            }
    }

    // ---------------------------------------------------------------- results

    /// <summary>Whether every chosen car has a finished shot, blurred the way a person wants it.</summary>
    public static bool IsFinished(List<CarShot> shots) => shots.Exists(s => !s.Out) && shots.TrueForAll(s => s.Out || (s.Made && !Changed(s)));

    /// <summary>The owner's other recordings with finished shots, in the order they were filmed.</summary>
    public static async Task<List<Video>> OthersAsync(AppDb db, Video video, CancellationToken ct = default)
    {
        var videos = await db.Videos.AsNoTracking().Where(v => v.OwnerId == video.OwnerId && v.Id != video.Id && v.Status == VideoStatus.Ready && db.Cars.Any(p => p.VideoId == v.Id)).ToListAsync(ct);
        var ids = videos.ConvertAll(v => v.Id);
        var ready = (await db.Cars.AsNoTracking().Where(p => ids.Contains(p.VideoId)).ToListAsync(ct)).Where(p => IsFinished(p.ReadShots())).Select(p => p.VideoId).ToHashSet();
        return [.. InOrder(videos.Where(v => ready.Contains(v.Id)))];
    }

    private static IOrderedEnumerable<Video> InOrder(IEnumerable<Video> videos) => videos.OrderBy(v => v.Taken, StringComparer.Ordinal).ThenBy(v => v.FileName, StringComparer.Ordinal);

    private async Task ExportAsync(AppDb db, Credits credits, EditJob job, Video video, Func<string, double, Task> report, CancellationToken ct)
    {
        var recordings = InOrder(await db.Videos.AsNoTracking().Where(v => v.Id == video.Id || (job.Also.Contains(v.Id) && v.OwnerId == video.OwnerId)).ToListAsync(ct)).ToList();
        var shots = new List<(Video From, CarShot Shot)>();
        foreach (var from in recordings)
        {
            var some = (await db.Cars.AsNoTracking().FirstOrDefaultAsync(p => p.VideoId == from.Id, ct))?.ReadShots() ?? [];
            if (!IsFinished(some)) throw new Library.RuleException($"Some shots of “{from.Title}” are not finished yet.");
            shots.AddRange(some.Where(s => !s.Out).OrderBy(s => s.Peak).Select(s => (from, s)));
        }
        var together = job.Together;
        string NameOf((Video From, CarShot Shot) s) => s.Shot.Car != "" ? s.Shot.Car : $"Car at {TimeSpan.FromSeconds(s.Shot.Peak):h\\.mm\\.ss}";
        // Shots without a name are never of the same car, also when two recordings have one at the same second.
        var groups = together ? [(Name: "Passing cars", Shots: shots)]
            : shots.GroupBy(s => s.Shot.Car != "" ? s.Shot.Car.ToUpperInvariant() : $"{s.From.Id} {s.Shot.Id}").Select(g => (Name: NameOf(g.First()), Shots: g.ToList())).ToList();
        for (var i = 0; i < groups.Count; i++)
        {
            var (name, parts) = groups[i];
            var files = new List<string>();
            foreach (var (from, shot) in parts)
            {
                files.Add(Path.Combine(_work, $"part-{files.Count}.mp4"));
                await GetAsync(from, $"clip-{shot.Id}.mp4", files[^1], ct);
                await report($"{name}: putting shots together", (i + 0.5 * files.Count / parts.Count) / groups.Count);
            }
            var output = Path.Combine(_work, "export.mp4");
            await JoinAsync(files, [.. parts.Select(p => p.Shot.Frames)], output, _threads, ct);
            files.ForEach(File.Delete);
            await AddVideoAsync(db, credits, parts[0].From, output, $"{name}.mp4", together ? $"{Short(video.Title)}: passing cars" : name, ct);
        }
    }

    /// <summary>Puts whole shots after each other. Sound is cut to the length of the picture, so every cut falls on the right frame.</summary>
    internal static async Task JoinAsync(IReadOnlyList<string> files, IReadOnlyList<int> frames, string output, int threads, CancellationToken ct)
    {
        var clips = new List<Clip>();
        foreach (var file in files) clips.Add(await Clip.ReadAsync(file, ct));
        var clip = clips.Find(c => c.HasSound) ?? clips[0];
        if (clips.Exists(c => c.RateText != clip.RateText)) throw new Library.RuleException("These recordings have different frame rates, so their shots cannot go into one video.");
        string Sound(int i) => !clip.HasSound ? "" : !clips[i].HasSound ? $";anullsrc=r=48000:cl=stereo,atrim=end={(frames[i] / clip.Rate).ToString("0.######", CultureInfo.InvariantCulture)}[a{i}]" : $";[{i}:a]asetpts=PTS-STARTPTS,apad,atrim=end={(frames[i] / clip.Rate).ToString("0.######", CultureInfo.InvariantCulture)}[a{i}]";
        var filter = string.Join(";", files.Select((_, i) => $"[{i}:v]setpts=PTS-STARTPTS[v{i}]{Sound(i)}")) + ";" +
            string.Concat(files.Select((_, i) => clip.HasSound ? $"[v{i}][a{i}]" : $"[v{i}]")) + $"concat=n={files.Count}:v=1:a={(clip.HasSound ? 1 : 0)}[j]{(clip.HasSound ? "[a]" : "")};[j]null[v]";
        string[] encode = [.. Follow.Encode(18, threads).SkipWhile(a => a != "-c:v")];
        await Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", .. files.SelectMany(f => (string[])["-threads", "2", "-i", f]), "-filter_complex", filter, "-map", "[v]",
            .. clip.HasSound ? (string[])["-map", "[a]", "-c:a", "aac", "-b:a", "192k"] : [], "-r", clip.RateText, .. encode, output], ct);
        var count = await Processor.RunAsync("ffprobe", ["-v", "error", "-count_packets", "-select_streams", "v:0", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", output], ct);
        if (int.Parse(count.Trim().Trim(','), CultureInfo.InvariantCulture) != frames.Sum()) throw new InvalidOperationException($"The result has {count.Trim()} frames instead of {frames.Sum()}.");
    }

    private async Task Make360Async(AppDb db, Credits credits, EditJob job, Video video, Func<string, double, Task> report, CancellationToken ct)
    {
        string input, output = Path.Combine(_work, "tagged.mp4"), name = Path.GetFileNameWithoutExtension(video.FileName), title = $"{Short(video.Title)} (360)";
        if (job.Kind == EditKind.Join360)
        {
            var other = await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == job.OtherId && v.OwnerId == video.OwnerId && v.Status == VideoStatus.Ready, ct) ?? throw new Library.RuleException("The recording of the other lens is gone.");
            if (Lens.Match(video.FileName).Groups[2].Value == "10") (video, other) = (other, video);
            name = Lens.Match(video.FileName).Groups[1].Value;
            var left = await SourceAsync(video, report, ct);
            var right = await SourceAsync(other, report, ct, video.Id);
            input = Path.Combine(_work, "joined.mp4");
            await StitchAsync(await Clip.ReadAsync(left, ct), right, job.LensAngle, input, _threads, part => report("Joining the two lenses", part), ct);
            title = $"{name} (360)";
        }
        else input = await SourceAsync(video, report, ct);
        try
        {
            await report("Marking it as 360 video", 0.99);
            await Spherical.TagAsync(input, output, ct);
            if (job.Kind == EditKind.Join360) File.Delete(input);
            await AddVideoAsync(db, credits, video, output, $"{name}_360.mp4", title, ct, job);
        }
        finally { File.Delete(output); }
    }

    /// <summary>Lays the two round pictures of a 360 camera out as one flat map of everything around it.</summary>
    internal static async Task StitchAsync(Clip left, string right, int angle, string output, int threads, Func<double, Task> report, CancellationToken ct)
    {
        int h = left.Height / 2 * 2, w = 2 * h;
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in (string[])["-v", "error", "-nostdin", "-y", "-progress", "pipe:1", "-filter_threads", $"{threads}", "-filter_complex_threads", $"{threads}", .. Processor.SafeInput, "-i", left.File, .. Processor.SafeInput, "-i", right,
            "-filter_complex", $"[0:V:0][1:V:0]hstack=shortest=1,v360=input=dfisheye:output=e:ih_fov={angle}:iv_fov={angle}:w={w}:h={h},format=yuv420p[v]", "-map", "[v]", "-map", "0:a:0?",
            "-c:v", "libx265", "-preset", "superfast", "-crf", "20", "-x265-params", $"log-level=error:pools={threads}", "-tag:v", "hvc1", "-c:a", "aac", "-b:a", "192k", "-shortest", output]) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        try
        {
            var error = process.StandardError.ReadToEndAsync(ct);
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], out var at)) await report(at / 1e6 / left.Duration);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new InvalidOperationException("ffmpeg could not join the lenses: " + (await error).Trim());
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }

    /// <summary>Makes the video of a project, or cuts a piece out of one video.</summary>
    private async Task RenderAsync(AppDb db, Credits credits, EditJob job, Video video, Func<string, double, Task> report, CancellationToken ct)
    {
        var timeline = Timeline.Read(job.Plan!);
        var used = timeline.Used.ToList();
        var videos = await db.Videos.AsNoTracking().Where(v => used.Contains(v.Id) && v.OwnerId == video.OwnerId && v.Status == VideoStatus.Ready).ToListAsync(ct);
        if (videos.Count < used.Count) throw new Library.RuleException("Something this project uses is no longer in your library.");
        var pairs = new List<(Guid Id, Video Main, Video? Other)>();
        foreach (var v in videos)
        {
            if (!IsLens(v)) { pairs.Add((v.Id, v, null)); continue; }
            var other = await OtherLensAsync(db, v) ?? throw new Library.RuleException($"The file of the other lens of “{v.Title}” is missing.");
            pairs.Add(Lens.Match(v.FileName).Groups[2].Value == "10" ? (v.Id, other, v) : (v.Id, v, other));
        }
        var files = pairs.SelectMany(p => (Video?[])[p.Main, p.Other]).OfType<Video>().DistinctBy(v => v.Id).ToList();
        if (new DriveInfo(_work).AvailableFreeSpace < files.Sum(f => f.Size) + (5L << 30)) throw new Library.RuleException("The server has too little free disk space for this project.");

        var folder = Path.Combine(_work, "render");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        try
        {
            var keep = files.Select(f => f.Id).ToArray();
            var sources = new Dictionary<Guid, Renderer.Source>();
            foreach (var (id, main, other) in pairs)
            {
                var file = await SourceAsync(main, report, ct, keep);
                var second = other is null ? null : await SourceAsync(other, report, ct, keep);
                if (main.Kind == VideoKind.Picture) { File.Copy(file, file = Path.Combine(folder, $"{id:N}")); sources[id] = new(file, null, main.Kind, false, false, "", 0, 1); }
                else if (main.Kind == VideoKind.Sound) sources[id] = new(file, null, main.Kind, false, true, "", 0, 1);
                else
                {
                    var clip = await Clip.ReadAsync(file, ct);
                    sources[id] = new(file, second, main.Kind, main.Is360, clip.HasSound, clip.Colours, clip.RateUp, clip.RateDown);
                }
            }
            var made = Path.Combine(folder, "made.mp4");
            // A piece of an ordinary video keeps the size it has.
            (int, int)? size = job.Kind == EditKind.Clip && timeline.Shape == Shape.Wide && !video.Is360 && !IsLens(video) ? (Math.Max(2, video.Width / 2 * 2), Math.Max(2, video.Height / 2 * 2)) : null;
            if (size is not null && await Clip.ReadAsync(sources[video.Id].File, ct) is var own && own.Width < own.Height != video.Width < video.Height) size = (size.Value.Item2, size.Value.Item1);
            await Renderer.RunAsync(timeline, job.Quality, sources, folder, made, _threads, part => report("Making the video", part), ct, size);
            if (timeline.Shape == Shape.Around)
            {
                var tagged = Path.Combine(folder, "tagged.mp4");
                await Spherical.TagAsync(made, tagged, ct);
                made = tagged;
            }
            var title = job.Kind == EditKind.Clip ? $"{Short(video.Title)} ({Times.Write(timeline.Parts[0].From)} to {Times.Write(timeline.Parts[0].To)})"
                : await db.Projects.Where(p => p.Id == job.ProjectId).Select(p => p.Title).FirstAsync(ct);
            if (job.Quality == Quality.Draft) title += " (draft)";
            await report("", 0);
            await AddVideoAsync(db, credits, video, made, $"{title.Replace(':', '.')}{(timeline.Shape == Shape.Around ? "_360" : "")}.mp4", title, ct, job);
        }
        finally { Directory.Delete(folder, true); }
    }

    private async Task AddVideoAsync(AppDb db, Credits credits, Video source, string file, string fileName, string title, CancellationToken ct, EditJob? job = null)
    {
        var video = new Video
        {
            Id = Guid.NewGuid(), OwnerId = source.OwnerId, Title = title, FileName = string.Concat(fileName.Split(Path.GetInvalidFileNameChars())), Size = new FileInfo(file).Length, Taken = source.Taken,
            Tags = [.. (await db.Tags.AsNoTracking().Where(t => t.VideoId == source.Id && t.Kind == TagKind.Album).ToListAsync(ct)).Select(t => new VideoTag { Kind = t.Kind, Name = t.Name })],
            StorageId = await Stores.CurrentAsync(db, source.OwnerId, ct), StreamKey = RandomNumberGenerator.GetBytes(16), Created = DateTimeOffset.UtcNow
        };
        if (video.StorageId is null && !(await credits.SpaceAsync(source.OwnerId, ct)).Fits(video.Size)) throw new Library.RuleException("Your storage is full, so there is no room for the result.");
        await Import.StoreAsync(db, stores, video, file);
        if (job is not null) await db.Edits.Where(e => e.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.ResultId, video.Id), ct);
        processor.Wake();
    }

    private static string Short(string title) => title[..Math.Min(title.Length, 180)];
}
