using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Media;

/// <summary>
/// Copies every original in the app's own storage to a backup folder. The "backup" container in compose.yaml saves the
/// database next to them. Streaming copies are left out: they can be made again. So are videos in an account's own bucket.
/// </summary>
public sealed class Backup(IServiceScopeFactory scopes, Stores stores, IConfiguration config, ILogger<Backup> log) : BackgroundService
{
    private static readonly char[] Unsafe = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private readonly string? _folder = config["Backup:Folder"] is { Length: > 0 } folder ? folder : null;
    private readonly int _keepDays = config.GetValue("Backup:KeepDays", 30);

    public bool IsOn => _folder is not null;
    public int Waiting { get; private set; }
    public string? Problem { get; private set; }

    /// <summary>When the database was last saved, from the newest file.</summary>
    public DateTimeOffset? LastDatabase => _folder is null ? null : Files(Path.Combine(_folder, "database"), "*.dump").Select(f => (DateTimeOffset?)f.LastWriteTimeUtc).Max();

    private static IEnumerable<FileInfo> Files(string folder, string pattern) => Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles(pattern) : [];

    private static string FolderOf(string root, Guid video) => Path.Combine(root, "videos", video.ToString("N"));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (_folder is null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(_folder, ct);
                Problem = null;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (Problem != e.Message) log.LogError(e, "The backup stopped; trying again every minute");
                Problem = e.Message;
            }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    private async Task RunOnceAsync(string root, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var videos = await db.Videos.AsNoTracking().Where(v => v.StorageId == null && !v.IsPreview && v.Status != VideoStatus.Uploading).OrderBy(v => v.Created).ToListAsync(ct);
        var missing = videos.Where(v => new FileInfo(PathOf(root, v)) is var file && (!file.Exists || file.Length != v.Size)).ToList();
        Waiting = missing.Count;
        foreach (var video in missing)
        {
            var file = PathOf(root, video);
            // It may have been deleted while earlier ones were copied.
            if (await db.Videos.AnyAsync(v => v.Id == video.Id, ct))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await using (var input = await (await stores.OfAsync(video, ct)).OpenAsync(video.OriginalPath, 0, null, ct) ?? throw new IOException($"The original of video {video.Id} is missing from the storage."))
                await using (var output = File.Create(file + ".part"))
                    await input.CopyToAsync(output, ct);
                if (new FileInfo(file + ".part").Length != video.Size) throw new IOException($"The backup of video {video.Id} arrived incomplete.");
                File.Move(file + ".part", file, overwrite: true);
            }
            Waiting--;
        }

        // Only videos that this library itself recorded as deleted; a folder it does not know is never touched.
        var limit = DateTimeOffset.UtcNow.AddDays(-_keepDays);
        foreach (var deleted in await db.Deleted.Where(d => d.When < limit).ToListAsync(ct))
        {
            if (Directory.Exists(FolderOf(root, deleted.Id))) Directory.Delete(FolderOf(root, deleted.Id), true);
            db.Deleted.Remove(deleted);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Keeps the original name where every file system allows it, so the backup is also useful without this app.</summary>
    private static string PathOf(string root, Video video)
    {
        var name = string.Concat(video.FileName.Select(c => char.IsControl(c) || Unsafe.Contains(c) ? '_' : c));
        var ending = Path.GetExtension(name);
        if (ending.Length > 10) ending = "";
        name = name[..^ending.Length];
        // File systems count bytes, and Greek letters have two.
        while (System.Text.Encoding.UTF8.GetByteCount(name) > 180) name = name[..^1];
        return Path.Combine(FolderOf(root, video.Id), (name + ending).TrimEnd('.', ' '));
    }

    /// <summary>"restore-videos": puts originals from the backup back into an empty storage, after the database was restored.</summary>
    public static async Task<int> RestoreAsync(IServiceProvider services)
    {
        if (services.GetRequiredService<IConfiguration>()["Backup:Folder"] is not { Length: > 0 } root)
        {
            Console.Error.WriteLine("Set BACKUP_FOLDER first.");
            return 1;
        }
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var stores = services.GetRequiredService<Stores>();

        // Unfinished uploads and short previews are not in the backup.
        await db.Videos.Where(v => v.Status == VideoStatus.Uploading && v.StorageId == null).ExecuteDeleteAsync();
        var lost = 0;
        foreach (var video in await db.Videos.Where(v => v.StorageId == null).OrderBy(v => v.Created).ToListAsync())
        {
            var store = await stores.OfAsync(video);
            if (await store.OpenAsync(video.OriginalPath, 0, 1, default) is { } there)
            {
                await there.DisposeAsync();
                Console.WriteLine($"THERE {video.FileName}");
                continue;
            }
            var file = PathOf(root, video);
            if (video.IsPreview) db.Videos.Remove(video);
            else if (!File.Exists(file) || new FileInfo(file).Length != video.Size)
            {
                lost++;
                (video.Status, video.Error) = (VideoStatus.Failed, "This video was not in the backup.");
                Console.WriteLine($"MISSING {video.FileName}");
            }
            else
            {
                var handle = await store.BeginUploadAsync(video.OriginalPath, default);
                await store.CompleteUploadAsync(video.OriginalPath, handle, await Import.SendAsync(store, video.OriginalPath, handle, file, video.Size), default);
                video.Status = VideoStatus.Queued; // the app then makes the streaming copy again
                Console.WriteLine($"RESTORED {video.FileName}");
            }
            await db.SaveChangesAsync();
        }
        return lost == 0 ? 0 : 2;
    }
}
