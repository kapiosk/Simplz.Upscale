using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web;

/// <summary>The rules for sharing and restoring, used by both the pages and the MCP tools. Callers check ownership.</summary>
public sealed class Library(AppDb db, UserManager<AppUser> users, Credits credits)
{
    private const int MaxWaiting = 20;
    private static readonly PasswordHasher<ShareLink> Hasher = new();

    public sealed class RuleException(string message) : Exception(message);

    public async Task<RestoreJob> AddJobAsync(Video video, RestoreSettings settings, double? previewAt)
    {
        if (video.IsPreview || video.Status != VideoStatus.Ready || video.Kind != VideoKind.Video) throw new RuleException("This video cannot be restored.");
        if (!settings.IsValid(video.Width, video.Height)) throw new RuleException("One of the settings is outside its range.");
        if (await db.Jobs.CountAsync(j => j.Video!.OwnerId == video.OwnerId && j.Status == RestoreStatus.Queued) >= MaxWaiting)
            throw new RuleException("There is a lot waiting already. Let some of it finish first.");

        if (!(await credits.BalanceAsync(video.OwnerId)).CanStart)
            throw new RuleException("You have no processing minutes left. Your monthly minutes start again on the 1st.");

        if (previewAt is null && await Stores.CurrentAsync(db, video.OwnerId) is null && (await credits.SpaceAsync(video.OwnerId)).IsFull)
            throw new RuleException("Your storage is full, so there is no room for the result. Get more or connect your own storage on the Account page, or delete something.");

        var job = new RestoreJob
        {
            Id = Guid.NewGuid(), VideoId = video.Id, Settings = settings, Created = DateTimeOffset.UtcNow,
            PreviewAt = previewAt is { } at ? Math.Clamp(at, 0, Math.Max(0, video.Duration - WorkerApi.PreviewSeconds)) : null
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job;
    }

    /// <summary>Says when and what a video is about. Restorations made later take this over.</summary>
    public async Task DescribeAsync(Video video, string? taken, IEnumerable<string> albums, IEnumerable<string> people)
    {
        taken = taken?.Trim();
        if (!string.IsNullOrEmpty(taken) && !IsDate(taken)) throw new RuleException("Write the date as 1987, 1987-12 or 1987-12-25.");
        VideoTag[] tags = [.. Tags(TagKind.Album, albums), .. Tags(TagKind.Person, people)];
        if (tags.Length > 60 || tags.Any(t => t.Name.Length > 60)) throw new RuleException("Use at most 60 albums and people for one video, each with at most 60 characters.");

        await using var change = await db.Database.BeginTransactionAsync();
        db.ChangeTracker.Clear(); // the old tags may be loaded
        await db.Videos.Where(v => v.Id == video.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Taken, string.IsNullOrEmpty(taken) ? null : taken));
        await db.Tags.Where(t => t.VideoId == video.Id).ExecuteDeleteAsync();
        db.Tags.AddRange(tags);
        await db.SaveChangesAsync();
        await change.CommitAsync();

        IEnumerable<VideoTag> Tags(TagKind kind, IEnumerable<string> names) => names.Select(n => n.Trim()).Where(n => n != "").Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Select(n => new VideoTag { VideoId = video.Id, Kind = kind, Name = n });
    }

    /// <summary>Fills in what the title of a new video says about its date, albums and people.</summary>
    public static async Task ReadTitleAsync(AppDb db, Video video, CancellationToken ct = default)
    {
        var known = await db.Tags.Where(t => db.Videos.Any(v => v.Id == t.VideoId && v.OwnerId == video.OwnerId)).Select(t => new { t.Kind, t.Name }).Distinct().OrderBy(t => t.Name).ToListAsync(ct);
        string[] Known(TagKind kind) => [.. known.Where(t => t.Kind == kind).Select(t => t.Name)];
        var hints = TitleHints.Read(video.Title, Known(TagKind.Album), Known(TagKind.Person), DateOnly.FromDateTime(DateTime.UtcNow));
        video.Taken = hints.Taken;
        video.Tags = [.. hints.Albums.Select(a => new VideoTag { Kind = TagKind.Album, Name = a }), .. hints.People.Select(p => new VideoTag { Kind = TagKind.Person, Name = p })];
    }

    private static bool IsDate(string text) => (string[])["yyyy", "yyyy-MM", "yyyy-MM-dd"] is var formats &&
        DateOnly.TryParseExact(text, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date) && date.Year is >= 1850 and <= 2200;

    /// <summary>Finds the text in the title, date, albums or people. Only for the owner's own videos.</summary>
    public static IQueryable<Video> Search(IQueryable<Video> videos, string? text)
    {
        foreach (var word in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(10))
        {
            var pattern = Like(word);
            videos = videos.Where(v => EF.Functions.ILike(v.Title, pattern, "\\") || EF.Functions.ILike(v.Taken!, pattern, "\\") || v.Tags.Any(t => EF.Functions.ILike(t.Name, pattern, "\\")));
        }
        return videos;
    }

    public static string Like(string text) => "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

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

    /// <summary>Accounts whose name or email contains the text, whatever its accents and capitals. An admin finds everyone; others only
    /// those they already know here, so that nobody can collect the addresses of strangers.</summary>
    public async Task<List<AppUser>> FindPeopleAsync(string me, string? text, int most)
    {
        var admin = await db.Users.AnyAsync(u => u.Id == me && u.IsAdmin);
        var people = await db.Users.AsNoTracking().Where(u => u.Id != me && (admin || u.ReferredById == me ||
            db.Users.Any(m => m.Id == me && m.ReferredById == u.Id) ||
            db.Grants.Any(g => (g.UserId == u.Id && g.Video!.OwnerId == me) || (g.UserId == me && g.Video!.OwnerId == u.Id)))).ToListAsync();
        var wanted = Plain(text ?? "");
        return [.. people.Where(u => !u.IsSuspended && (Plain(u.DisplayName).Contains(wanted) || Plain(u.Email!).Contains(wanted)))
            .OrderByDescending(u => Plain(u.DisplayName).StartsWith(wanted, StringComparison.Ordinal)).ThenBy(u => Plain(u.DisplayName), StringComparer.Ordinal).Take(most)];
    }

    internal static string Plain(string text) => string.Concat(text.Trim().Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)).ToLowerInvariant().Replace('ς', 'σ');

    /// <summary>Shares several videos of one owner with an account. It only adds: a video already shared keeps what was allowed before.</summary>
    public async Task<string> ShareSeveralAsync(string ownerId, Guid[] ids, string? email, bool download)
    {
        var user = await users.FindByEmailAsync(email ?? "") ?? throw new RuleException("Nobody here uses that email. Invite them first on the People page.");
        if (user.Id == ownerId) throw new RuleException("That is your own account.");
        var videos = await db.Videos.Where(v => ids.Contains(v.Id) && v.OwnerId == ownerId && !v.IsPreview).Include(v => v.Grants.Where(g => g.UserId == user.Id)).ToListAsync();
        if (videos.Count == 0) throw new RuleException("Tick at least one video to share.");
        var already = 0;
        foreach (var video in videos)
        {
            if (video.Grants is [var grant]) { already++; grant.AllowDownload |= download; }
            else db.Grants.Add(new VideoGrant { VideoId = video.Id, UserId = user.Id, AllowDownload = download });
        }
        await db.SaveChangesAsync();
        return $"{user.DisplayName} can now watch {(videos.Count == 1 ? "1 video" : $"{videos.Count} videos")} you ticked{(download ? ", and download them" : "")}." +
            (already == 0 ? "" : $" {already} of them {(already == 1 ? "was" : "were")} already shared.");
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
