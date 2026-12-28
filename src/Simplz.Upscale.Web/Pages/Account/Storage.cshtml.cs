using System.Net;
using System.Text.RegularExpressions;
using Amazon.S3;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed partial class StorageModel(AppDb db, Stores stores, IConfiguration config, ILogger<StorageModel> log) : PageModel
{
    public sealed class Fields
    {
        public string? Endpoint { get; set; }
        public string? Region { get; set; }
        public string? Bucket { get; set; }
        public string? AccessKey { get; set; }
        public string? SecretKey { get; set; }
    }

    [BindProperty] public Fields Input { get; set; } = new();
    [TempData] public string? Message { get; set; }
    public string? Error { get; private set; }
    public List<AccountStorage> Storages { get; private set; } = [];
    public Dictionary<Guid, int> Counts { get; private set; } = [];
    public int SharedCount { get; private set; }

    public string Videos(int count) => count switch { 0 => "No videos", 1 => "1 video", _ => $"{count} videos" };

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var me = Access.UserId(User);
        Storages = await db.Storages.Where(s => s.UserId == me).OrderByDescending(s => s.Created).ToListAsync();
        // Previews count too: they also keep a storage in use.
        var counts = await db.Videos.Where(v => v.OwnerId == me).GroupBy(v => v.StorageId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        Counts = counts.Where(c => c.Key is not null).ToDictionary(c => c.Key!.Value, c => c.Count);
        SharedCount = counts.Find(c => c.Key is null)?.Count ?? 0;
        await next();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var endpoint = (Input.Endpoint ?? "").Trim().TrimEnd('/');
        var storage = new AccountStorage
        {
            Id = Guid.NewGuid(), UserId = Access.UserId(User), Endpoint = endpoint, Region = (Input.Region ?? "").Trim(), Bucket = (Input.Bucket ?? "").Trim(),
            AccessKey = (Input.AccessKey ?? "").Trim(), SecretKey = (Input.SecretKey ?? "").Trim(), Created = DateTimeOffset.UtcNow
        };
        if (Check(storage) is { } wrong) return Refuse(wrong);

        storage.SecretKey = stores.Protect(storage.SecretKey);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await stores.TestAsync(storage, limit.Token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.LogInformation("Storage test failed: {Type} {Message}", e.GetType().Name, e.Message);
            return Refuse(e switch
            {
                AmazonS3Exception { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => "The service refused the keys, or they may not list, read, write and delete in this bucket.",
                AmazonS3Exception { StatusCode: HttpStatusCode.NotFound } => "There is no bucket with that name there.",
                AmazonS3Exception { StatusCode: HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect } => "The bucket is in another region.",
                _ => "The storage could not be reached or did not work as expected. Check the address and the region. It must have a public internet address, unless the server's administrator allows others."
            });
        }

        if (Storages.Find(s => s.Endpoint == storage.Endpoint && s.Bucket == storage.Bucket) is { } known)
        {
            (known.Region, known.AccessKey, known.SecretKey) = (storage.Region, storage.AccessKey, storage.SecretKey);
            await db.SaveChangesAsync();
            stores.Forget(known.Id);
            storage = known;
        }
        else
        {
            if (Storages.Count >= 10) return Refuse("Disconnect a bucket you no longer use first.");
            db.Storages.Add(storage);
            await db.SaveChangesAsync();
        }
        await UseAsync(storage.Id);
        Message = "Connected. New videos go to this bucket.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUseAsync(Guid? id)
    {
        if (id is not null && !Storages.Exists(s => s.Id == id)) return NotFound();
        await UseAsync(id);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid id)
    {
        if (Storages.Find(s => s.Id == id) is not { } storage) return NotFound();
        if (Counts.ContainsKey(id)) return Refuse("There are still videos in this bucket.");
        db.Storages.Remove(storage);
        await db.SaveChangesAsync();
        stores.Forget(id);
        return RedirectToPage();
    }

    private async Task UseAsync(Guid? id)
    {
        var me = Access.UserId(User);
        await using var change = await db.Database.BeginTransactionAsync();
        await db.Storages.Where(s => s.UserId == me && s.IsCurrent).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsCurrent, false));
        await db.Storages.Where(s => s.UserId == me && s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsCurrent, true));
        await change.CommitAsync();
    }

    private string? Check(AccountStorage s)
    {
        if (s.Endpoint != "")
        {
            var http = config.GetValue<bool>("AllowPrivateStorage");
            if (!Uri.TryCreate(s.Endpoint, UriKind.Absolute, out var url) || !(url.Scheme == "https" || http && url.Scheme == "http") ||
                url.UserInfo != "" || url.PathAndQuery != "/" || url.Fragment != "")
                return "The address must look like https://s3.example.com, without the bucket name.";
        }
        if (!RegionName().IsMatch(s.Region)) return "That is not a region name.";
        if (!BucketName().IsMatch(s.Bucket)) return "That is not a bucket name.";
        // Without keys the server would use its own identity.
        return s.AccessKey == "" || s.SecretKey == "" ? "Both keys are needed." : null;
    }

    private PageResult Refuse(string error)
    {
        Error = error;
        return Page();
    }

    [GeneratedRegex(@"\A[a-z0-9-]{1,40}\z")] private static partial Regex RegionName();
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]\z")] private static partial Regex BucketName();
}
