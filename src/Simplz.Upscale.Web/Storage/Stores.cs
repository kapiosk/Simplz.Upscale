using System.Collections.Concurrent;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Storage;

/// <summary>Finds the storage a video lives in: the app's own, or one its owner connected.</summary>
public sealed class Stores(IObjectStore shared, IServiceScopeFactory scopes, IDataProtectionProvider protection, IConfiguration config)
{
    private readonly ConcurrentDictionary<Guid, S3Store> _own = new();
    private readonly IDataProtector _protector = protection.CreateProtector("AccountStorage");
    private readonly bool _allowPrivate = config.GetValue<bool>("AllowPrivateStorage");

    public async Task<IObjectStore> OfAsync(Video video, CancellationToken ct = default)
    {
        if (video.StorageId is not { } id) return shared;
        if (_own.TryGetValue(id, out var known)) return known;
        await using var scope = scopes.CreateAsyncScope();
        var storage = await scope.ServiceProvider.GetRequiredService<AppDb>().Storages.AsNoTracking().FirstAsync(s => s.Id == id, ct);
        return _own.GetOrAdd(id, _ => Open(storage));
    }

    /// <summary>Where new videos of this account go; empty means the app's own storage.</summary>
    public static Task<Guid?> CurrentAsync(AppDb db, string owner, CancellationToken ct = default) =>
        db.Storages.Where(s => s.UserId == owner && s.IsCurrent).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);

    public string Protect(string secret) => _protector.Protect(secret);

    /// <summary>Call after changing the keys, so that the next use reads them again.</summary>
    public void Forget(Guid id) => _own.TryRemove(id, out _);

    /// <summary>Stores, reads and removes a small file, in the same way as a video. Throws when any of it fails.</summary>
    public async Task TestAsync(AccountStorage storage, CancellationToken ct)
    {
        using var store = Open(storage);
        await store.FindBucketAsync(ct);
        var folder = $"videos/connection-test-{Guid.NewGuid():N}/";
        var data = "Simplz.Upscale connection test"u8.ToArray();
        var handle = await store.BeginUploadAsync(folder + "test", ct);
        var tag = await store.UploadPartAsync(folder + "test", handle, 1, new MemoryStream(data), ct);
        await store.CompleteUploadAsync(folder + "test", handle, [(1, tag)], ct);
        await using (var stream = await store.OpenAsync(folder + "test", 0, null, ct) ?? throw new IOException("The test file did not arrive."))
        {
            var read = new MemoryStream();
            await stream.CopyToAsync(read, ct);
            if (!read.ToArray().AsSpan().SequenceEqual(data)) throw new IOException("The test file came back different.");
        }
        await store.DeleteFolderAsync(folder, ct);
        if (await store.OpenAsync(folder + "test", 0, null, ct) is { } left)
        {
            await left.DisposeAsync();
            throw new IOException("The test file could not be deleted.");
        }
    }

    private S3Store Open(AccountStorage s) => new(new StorageOptions
    {
        Bucket = s.Bucket,
        S3 = new() { Endpoint = s.Endpoint, Region = s.Region, AccessKey = s.AccessKey, SecretKey = _protector.Unprotect(s.SecretKey) }
    }, publicOnly: !_allowPrivate);
}
