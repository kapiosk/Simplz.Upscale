using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Simplz.Upscale.Web.Storage;

public sealed class S3Store : IObjectStore, IDisposable
{
    private readonly AmazonS3Client _s3;
    private readonly string _bucket;

    public S3Store(StorageOptions options, bool publicOnly = false)
    {
        _bucket = options.Bucket;
        var config = new AmazonS3Config
        {
            // Many S3-compatible services do not understand Amazon's newer checksum headers.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            AuthenticationRegion = options.S3.Region
        };
        if (string.IsNullOrEmpty(options.S3.Endpoint)) config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.S3.Region);
        else (config.ServiceURL, config.ForcePathStyle) = (options.S3.Endpoint, true);

        if (publicOnly) (config.HttpClientFactory, config.MaxErrorRetry) = (new PublicHttp(), 2);

        // Without keys, the SDK uses the identity of the machine it runs on.
        _s3 = string.IsNullOrEmpty(options.S3.AccessKey)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(options.S3.AccessKey, options.S3.SecretKey), config);
    }

    /// <summary>Throws when the bucket does not exist or may not be listed. Some services quietly create one on the first write.</summary>
    public Task FindBucketAsync(CancellationToken ct) => _s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, MaxKeys = 1 }, ct);

    public async Task PrepareAsync(CancellationToken ct)
    {
        try
        {
            await _s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, MaxKeys = 1 }, ct);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            await _s3.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, ct);
        }
    }

    public async Task<string> BeginUploadAsync(string path, CancellationToken ct) =>
        (await _s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = _bucket, Key = path }, ct)).UploadId;

    public async Task<string> UploadPartAsync(string path, string handle, int number, Stream data, CancellationToken ct) =>
        (await _s3.UploadPartAsync(new UploadPartRequest
        {
            BucketName = _bucket, Key = path, UploadId = handle, PartNumber = number, InputStream = data, PartSize = data.Length
        }, ct)).ETag;

    public Task CompleteUploadAsync(string path, string handle, IReadOnlyList<(int Number, string Tag)> parts, CancellationToken ct) =>
        _s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
        {
            BucketName = _bucket, Key = path, UploadId = handle, PartETags = [.. parts.Select(p => new PartETag(p.Number, p.Tag))]
        }, ct);

    public async Task AbortUploadAsync(string path, string handle, CancellationToken ct)
    {
        try
        {
            await _s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = _bucket, Key = path, UploadId = handle }, ct);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound) { }
    }

    public Task PutFileAsync(string path, string file, CancellationToken ct) =>
        _s3.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = path, FilePath = file }, ct);

    public async Task<Stream?> OpenAsync(string path, long offset, long? length, CancellationToken ct)
    {
        var request = new GetObjectRequest { BucketName = _bucket, Key = path };
        if (offset > 0 || length is not null) request.ByteRange = new ByteRange(offset, length is { } l ? offset + l - 1 : long.MaxValue);
        try
        {
            return (await _s3.GetObjectAsync(request, ct)).ResponseStream;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteFolderAsync(string folder, CancellationToken ct)
    {
        while (true)
        {
            var page = await _s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, Prefix = folder }, ct);
            if (page.S3Objects is not { Count: > 0 } found) return;
            // One by one: bulk delete needs a checksum header that some compatible services reject.
            await Parallel.ForEachAsync(found, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                async (o, token) => await _s3.DeleteObjectAsync(_bucket, o.Key, token));
        }
    }

    public void Dispose() => _s3.Dispose();
}
