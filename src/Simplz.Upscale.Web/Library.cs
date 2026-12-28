using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web;

/// <summary>The rules for sharing and restoring, used by both the pages and the MCP tools. Callers check ownership.</summary>
public sealed class Library(AppDb db, UserManager<AppUser> users, Credits credits)
{
    private const int MaxWaiting = 20;
    private static readonly PasswordHasher<ShareLink> Hasher = new();

    public sealed class RuleException(string message) : Exception(message);

    public async Task<RestoreJob> AddJobAsync(Video video, RestoreSettings settings, double? previewAt)
    {
        if (video.IsPreview || video.Status != VideoStatus.Ready) throw new RuleException("This video cannot be restored.");
        if (!settings.IsValid(video.Width, video.Height)) throw new RuleException("One of the settings is outside its range.");
        if (await db.Jobs.CountAsync(j => j.Video!.OwnerId == video.OwnerId && j.Status == RestoreStatus.Queued) >= MaxWaiting)
            throw new RuleException("There is a lot waiting already. Let some of it finish first.");

        if (!(await credits.BalanceAsync(video.OwnerId)).CanStart)
            throw new RuleException("You have no processing minutes left. Your monthly minutes start again on the 1st.");

        var job = new RestoreJob
        {
            Id = Guid.NewGuid(), VideoId = video.Id, Settings = settings, Created = DateTimeOffset.UtcNow,
            PreviewAt = previewAt is { } at ? Math.Clamp(at, 0, Math.Max(0, video.Duration - WorkerApi.PreviewSeconds)) : null
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job;
    }

    /// <summary>Cancels a job of this owner. Time already spent on it still counts.</summary>
    public async Task<bool> CancelJobAsync(Guid jobId, string ownerId)
    {
        if (await db.Jobs.Where(j => j.Id == jobId && j.Video!.OwnerId == ownerId && (j.Status == RestoreStatus.Queued || j.Status == RestoreStatus.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, RestoreStatus.Cancelled)) == 0) return false;
        await credits.SettleAsync(jobId);
        return true;
    }

    public async Task<ShareLink> AddLinkAsync(Video video, string label, int days, string? password, bool watermark, bool download)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 80) throw new RuleException("Say who the link is for, in at most 80 characters.");
        if (days is < 0 or > 365) throw new RuleException("A link can work for 1 to 365 days, or 0 for no end date.");
        var link = new ShareLink
        {
            Id = Guid.NewGuid(), VideoId = video.Id, Token = Access.RandomToken(), Label = label.Trim(), Watermark = watermark, AllowDownload = download,
            Created = DateTimeOffset.UtcNow, Expires = days == 0 ? null : DateTimeOffset.UtcNow.AddDays(days)
        };
        if (!string.IsNullOrEmpty(password)) link.PasswordHash = Hasher.HashPassword(link, password);
        db.Links.Add(link);
        await db.SaveChangesAsync();
        return link;
    }

    public async Task ShareWithAsync(Video video, string? email, bool download)
    {
        var user = await users.FindByEmailAsync(email ?? "") ?? throw new RuleException("Nobody here uses that email. Invite them first on the People page.");
        if (user.Id == video.OwnerId) throw new RuleException("That is the owner's own account.");
        if (await db.Grants.FindAsync(video.Id, user.Id) is { } grant) grant.AllowDownload = download;
        else db.Grants.Add(new VideoGrant { VideoId = video.Id, UserId = user.Id, AllowDownload = download });
        await db.SaveChangesAsync();
    }
}
