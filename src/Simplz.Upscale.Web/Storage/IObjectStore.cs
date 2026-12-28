namespace Simplz.Upscale.Web.Storage;

/// <summary>Private file storage. Nothing in it is ever linked to directly; the app streams everything.</summary>
public interface IObjectStore
{
    Task PrepareAsync(CancellationToken ct);
    Task<string> BeginUploadAsync(string path, CancellationToken ct);

    /// <summary>Stores one piece (numbered from 1) and returns the tag needed to finish the upload.</summary>
    Task<string> UploadPartAsync(string path, string handle, int number, Stream data, CancellationToken ct);
    Task CompleteUploadAsync(string path, string handle, IReadOnlyList<(int Number, string Tag)> parts, CancellationToken ct);
    Task AbortUploadAsync(string path, string handle, CancellationToken ct);
    Task PutFileAsync(string path, string file, CancellationToken ct);

    /// <summary>Opens a file, or a byte range of it. Returns null when it does not exist.</summary>
    Task<Stream?> OpenAsync(string path, long offset, long? length, CancellationToken ct);
    Task DeleteFolderAsync(string folder, CancellationToken ct);
}

public sealed class StorageOptions
{
    /// <summary>"S3" or "Azure".</summary>
    public string Provider { get; set; } = "S3";

    /// <summary>Bucket (S3) or container (Azure) name.</summary>
    public string Bucket { get; set; } = "videos";
    public S3Options S3 { get; set; } = new();
    public AzureOptions Azure { get; set; } = new();

    public sealed class S3Options
    {
        /// <summary>Empty for Amazon itself; otherwise the address of the S3-compatible service.</summary>
        public string? Endpoint { get; set; }
        public string Region { get; set; } = "us-east-1";
        public string? AccessKey { get; set; }
        public string? SecretKey { get; set; }
    }

    public sealed class AzureOptions
    {
        public string? ConnectionString { get; set; }
    }
}
