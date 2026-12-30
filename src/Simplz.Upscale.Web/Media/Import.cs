using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Media;

/// <summary>
/// "import [--owner email] files…" adds files from the server's own disk to an account. It is a command, not a page:
/// whoever can run it already controls the server. The running app then prepares the videos.
/// </summary>
public static class Import
{
    private static readonly string[] Endings = [".restored", ".upscaled"];

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        string? email = null;
        if (args is ["--owner", var given, ..]) (email, args) = (given, args[2..]);
        if (args.Length == 0) return Fail("Usage: import [--owner email] files…");
        if (args.FirstOrDefault(f => !File.Exists(f)) is { } missing) return Fail($"File not found: {missing}");

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var stores = scope.ServiceProvider.GetRequiredService<Stores>();

        var normal = email?.ToUpperInvariant();
        var owners = await db.Users.Where(u => normal == null || u.NormalizedEmail == normal).OrderBy(u => u.Id).Take(2).ToListAsync();
        if (owners.Count == 0) return Fail(email is null ? "Create an account first." : "No account uses that email.");
        if (owners.Count > 1) return Fail("There are several accounts; choose one with --owner email.");

        foreach (var file in args) await AddAsync(file, owners[0].Id, db, stores);
        return 0;
    }

    private static async Task AddAsync(string file, string owner, AppDb db, Stores stores)
    {
        var name = Path.GetFileName(file);
        var size = new FileInfo(file).Length;
        if (await db.Videos.AnyAsync(v => v.OwnerId == owner && v.FileName == name && v.Size == size && v.Status != VideoStatus.Uploading))
        {
            Console.WriteLine($"SKIPPED {name}: already in the library");
            return;
        }

        var title = Path.GetFileNameWithoutExtension(name);
        if (Array.Find(Endings, e => title.EndsWith(e, StringComparison.OrdinalIgnoreCase)) is { } ending) title = title[..^ending.Length];
        var video = new Video
        {
            Id = Guid.NewGuid(), OwnerId = owner, FileName = name, Title = title, Size = size,
            StorageId = await Stores.CurrentAsync(db, owner), StreamKey = RandomNumberGenerator.GetBytes(16), Created = DateTimeOffset.UtcNow
        };
        await Library.ReadTitleAsync(db, video);
        await StoreAsync(db, stores, video, file);
        Console.WriteLine($"ADDED {name} ({size:N0} bytes)");
    }

    /// <summary>Adds a new video to the library with a file from this disk. The processor then prepares it.</summary>
    public static async Task StoreAsync(AppDb db, Stores stores, Video video, string file)
    {
        var store = await stores.OfAsync(video);
        video.UploadHandle = await store.BeginUploadAsync(video.OriginalPath, default);
        db.Videos.Add(video);
        await db.SaveChangesAsync();
        try
        {
            var parts = await SendAsync(store, video.OriginalPath, video.UploadHandle, file, video.Size);
            await store.CompleteUploadAsync(video.OriginalPath, video.UploadHandle, parts, default);
        }
        catch
        {
            await store.AbortUploadAsync(video.OriginalPath, video.UploadHandle, default);
            db.Videos.Remove(video);
            await db.SaveChangesAsync();
            throw;
        }
        video.Status = VideoStatus.Queued;
        await db.SaveChangesAsync();
    }

    /// <summary>Sends a file in pieces and returns their tags.</summary>
    public static async Task<List<(int, string)>> SendAsync(IObjectStore store, string path, string handle, string file, long size)
    {
        await using var input = File.OpenRead(file);
        var parts = new List<(int, string)>();
        var buffer = new byte[Uploads.PartSize];
        int read;
        while ((read = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false)) > 0)
        {
            using var part = new MemoryStream(buffer, 0, read);
            parts.Add((parts.Count + 1, await store.UploadPartAsync(path, handle, parts.Count + 1, part, default)));
        }
        return input.Position == size ? parts : throw new IOException($"{Path.GetFileName(file)} changed while it was being read.");
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
