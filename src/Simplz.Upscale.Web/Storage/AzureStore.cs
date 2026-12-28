using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace Simplz.Upscale.Web.Storage;

public sealed class AzureStore(StorageOptions options) : IObjectStore
{
    private readonly BlobContainerClient _container = new(options.Azure.ConnectionString, options.Bucket);

    public Task PrepareAsync(CancellationToken ct) => _container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);

    // Azure has no upload session: blocks wait by name until they are committed, and expire after a week.
    public Task<string> BeginUploadAsync(string path, CancellationToken ct) => Task.FromResult("");

    public async Task<string> UploadPartAsync(string path, string handle, int number, Stream data, CancellationToken ct)
    {
        var id = Convert.ToBase64String(Encoding.ASCII.GetBytes(number.ToString("D6")));
        await _container.GetBlockBlobClient(path).StageBlockAsync(id, data, cancellationToken: ct);
        return id;
    }

    public Task CompleteUploadAsync(string path, string handle, IReadOnlyList<(int Number, string Tag)> parts, CancellationToken ct) =>
        _container.GetBlockBlobClient(path).CommitBlockListAsync(parts.Select(p => p.Tag), cancellationToken: ct);

    public Task AbortUploadAsync(string path, string handle, CancellationToken ct) => Task.CompletedTask;

    public Task PutFileAsync(string path, string file, CancellationToken ct) =>
        _container.GetBlobClient(path).UploadAsync(file, overwrite: true, ct);

    public async Task<Stream?> OpenAsync(string path, long offset, long? length, CancellationToken ct)
    {
        try
        {
            var response = await _container.GetBlobClient(path)
                .DownloadStreamingAsync(new BlobDownloadOptions { Range = new HttpRange(offset, length) }, ct);
            return response.Value.Content;
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            return null;
        }
    }

    public async Task DeleteFolderAsync(string folder, CancellationToken ct)
    {
        await foreach (var blob in _container.GetBlobsAsync(new GetBlobsOptions { Prefix = folder }, ct))
            await _container.DeleteBlobIfExistsAsync(blob.Name, cancellationToken: ct);
    }
}
