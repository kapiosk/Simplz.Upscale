using Microsoft.AspNetCore.Identity;

namespace Simplz.Upscale.Web.Data;

public sealed class AppUser : IdentityUser
{
    public string DisplayName { get; set; } = "";
    public bool IsAdmin { get; set; }

    /// <summary>This account's own limits: empty follows the general ones, -1 means none.</summary>
    public int? MonthlyMinutes { get; set; }
    public int? StorageGB { get; set; }

    public string? ReferralCode { get; set; }
    public string? ReferredById { get; set; }
    public bool ReferralRewarded { get; set; }

    /// <summary>When this account last looked at its jobs; later results are counted in the menu.</summary>
    public DateTimeOffset? JobsSeen { get; set; }

    /// <summary>Where to announce finished videos: an ntfy topic, the account's email, or both.</summary>
    public string? NotifyTopic { get; set; }
    public bool NotifyEmail { get; set; }

    /// <summary>The address this account uses for the site, for links in messages.</summary>
    public string? SiteUrl { get; set; }

    /// <summary>Suspending is a lockout without an end. The short lockout after wrong passwords is not a suspension.</summary>
    public static readonly DateTimeOffset SuspendedUntil = new(9000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public bool IsSuspended => LockoutEnd >= SuspendedUntil;
}

/// <summary>The general limits, set by the admin. There is one row at most.</summary>
public sealed class Policy
{
    public int Id { get; set; } = 1;
    public bool CreditsEnabled { get; set; }
    public int MonthlyMinutes { get; set; } = 300;
    public int? StorageGB { get; set; } = 10;
    public bool ReferralsEnabled { get; set; }
    public int NewMemberMinutes { get; set; } = 60;
    public int ReferrerMinutes { get; set; } = 60;
    public int MaxReferrals { get; set; } = 10;
}

/// <summary>One line in an account's history of processing minutes.</summary>
public sealed class CreditEntry
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";

    /// <summary>Set for jobs, empty for minutes that were given.</summary>
    public Guid? JobId { get; set; }

    /// <summary>How long the job took.</summary>
    public decimal Minutes { get; set; }

    /// <summary>The part paid from the month's allowance.</summary>
    public decimal FromAllowance { get; set; }

    /// <summary>Change of the extra minutes: positive when given, negative when used.</summary>
    public decimal Extra { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public enum OfferKind { Minutes, Storage }

/// <summary>Something the admin sells: extra minutes, paid once, or extra storage, paid every month.</summary>
public sealed class Offer
{
    public Guid Id { get; set; }
    public OfferKind Kind { get; set; }

    /// <summary>Minutes, or GB.</summary>
    public int Amount { get; set; }
    public int PriceCents { get; set; }
}

/// <summary>Pending waits for the payment. Active and Unpaid are for storage, which is paid monthly.</summary>
public enum PurchaseStatus { Pending, Paid, Active, Unpaid, Ended, Abandoned }

/// <summary>What an account bought. The payment itself, and every card detail, stays at Stripe.</summary>
public sealed class Purchase
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public OfferKind Kind { get; set; }
    public int Amount { get; set; }
    public int PriceCents { get; set; }
    public string Currency { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string? SubscriptionId { get; set; }
    public PurchaseStatus Status { get; set; }

    /// <summary>Set once a monthly purchase was cancelled: the end of the time already paid for.</summary>
    public DateTimeOffset? Ends { get; set; }
    public DateTimeOffset Created { get; set; }
}

/// <summary>Remembers a deleted video until its backup is removed too.</summary>
public sealed class DeletedVideo
{
    public Guid Id { get; set; }
    public DateTimeOffset When { get; set; }
}

public enum TagKind { Album, Person }

/// <summary>An album a video is in, or a person who is in it. Only the owner sees these.</summary>
public sealed class VideoTag
{
    public Guid VideoId { get; set; }
    public TagKind Kind { get; set; }
    public string Name { get; set; } = "";
}

public enum VideoStatus { Uploading, Queued, Processing, Ready, Failed }

public sealed class Video
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public AppUser? Owner { get; set; }
    public string Title { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public VideoStatus Status { get; set; }
    public string? Error { get; set; }
    public string UploadHandle { get; set; } = "";
    public List<VideoPart> Parts { get; set; } = [];

    /// <summary>When it was filmed, as exactly as known: 1987, 1987-12 or 1987-12-25.</summary>
    public string? Taken { get; set; }
    public List<VideoTag> Tags { get; set; } = [];

    /// <summary>When Claude last described this video; empty means it has not looked at it yet.</summary>
    public DateTimeOffset? LookedAt { get; set; }
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>Its file is marked as 360 video.</summary>
    public bool Is360 { get; set; }
    public VideoKind Kind { get; set; }

    /// <summary>The AES-128 key of the streaming copy. It never goes into the bucket.</summary>
    public byte[] StreamKey { get; set; } = [];
    public DateTimeOffset Created { get; set; }
    public List<ShareLink> Links { get; set; } = [];
    public List<VideoGrant> Grants { get; set; } = [];

    /// <summary>The video this one was made from, when it came out of a restoration.</summary>
    public Guid? SourceId { get; set; }
    public Video? Source { get; set; }

    /// <summary>A short before/after sample. Shown with its source, not in the library.</summary>
    public bool IsPreview { get; set; }

    /// <summary>The owner's own storage that holds this video; empty means the app's storage.</summary>
    public Guid? StorageId { get; set; }

    /// <summary>Also true when the original is gone, or when a file made with the command line tool was added; its name still tells.</summary>
    public bool IsRestored => !IsPreview && (SourceId is not null || Path.GetFileNameWithoutExtension(FileName) is var name &&
        (name.EndsWith(".restored", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".upscaled", StringComparison.OrdinalIgnoreCase)));

    public string DownloadLabel => IsPreview ? "Download preview" : IsRestored ? "Download restored version" : "Download original";

    public string OriginalPath => $"videos/{Id:N}/original";
    public string StreamPath => $"videos/{Id:N}/stream/";
    public string Folder => $"videos/{Id:N}/";
}

/// <summary>An S3 bucket that an account connected for its own videos.</summary>
public sealed class AccountStorage
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }

    /// <summary>Empty for Amazon itself.</summary>
    public string Endpoint { get; set; } = "";
    public string Region { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string AccessKey { get; set; } = "";

    /// <summary>Encrypted with the app's data-protection keys.</summary>
    public string SecretKey { get; set; } = "";

    /// <summary>New videos go here. Earlier storages stay for the videos already in them.</summary>
    public bool IsCurrent { get; set; }
    public DateTimeOffset Created { get; set; }
}

/// <summary>One uploaded piece of a file, so an interrupted upload can continue.</summary>
public sealed class VideoPart
{
    public Guid VideoId { get; set; }
    public int Number { get; set; }
    public string Tag { get; set; } = "";
}

/// <summary>A public link. Anyone who has it can watch, within its limits.</summary>
public sealed class ShareLink
{
    public Guid Id { get; set; }
    public Guid VideoId { get; set; }
    public Video? Video { get; set; }
    public string Token { get; set; } = "";
    public string Label { get; set; } = "";
    public string? PasswordHash { get; set; }
    public bool AllowDownload { get; set; }
    public bool Watermark { get; set; }
    public DateTimeOffset? Expires { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? LastViewed { get; set; }
    public int Views { get; set; }

    public bool IsActive(DateTimeOffset now) => Expires is null || Expires > now;
}

/// <summary>Lets another account watch a video.</summary>
public sealed class VideoGrant
{
    public Guid VideoId { get; set; }
    public Video? Video { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public bool AllowDownload { get; set; }
}

public enum RestoreStatus { Queued, Running, Done, Failed, Cancelled }

/// <summary>Work for the restoration worker: a whole video, or a short preview.</summary>
public sealed class RestoreJob
{
    public Guid Id { get; set; }
    public Guid VideoId { get; set; }
    public Video? Video { get; set; }
    public Restore.RestoreSettings Settings { get; set; } = new();

    /// <summary>Second where the preview starts; empty for the whole video.</summary>
    public double? PreviewAt { get; set; }
    public RestoreStatus Status { get; set; }
    public int Percent { get; set; }
    public string Stage { get; set; } = "";
    public string? Error { get; set; }
    public Guid? ResultId { get; set; }
    public Video? Result { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset? LastSeen { get; set; }

    /// <summary>Time the worker spent on it.</summary>
    public double Seconds { get; set; }

    /// <summary>The owner was told, or did not want to be.</summary>
    public bool Notified { get; set; }
}

public enum EditKind { Mark360, Join360, Scan, Find, Make, Blur, Export, Clip, Project }

/// <summary>Work on a video that this app does itself: 360 video and shots of passing cars.</summary>
public sealed class EditJob
{
    public Guid Id { get; set; }
    public Guid VideoId { get; set; }
    public Video? Video { get; set; }
    public EditKind Kind { get; set; }

    /// <summary>For joining: the recording of the other lens, and how many degrees each lens sees.</summary>
    public Guid? OtherId { get; set; }
    public int LensAngle { get; set; }

    /// <summary>For exporting: one video with every car, instead of one for each.</summary>
    public bool Together { get; set; }

    /// <summary>For exporting: other recordings whose shots go into the same videos.</summary>
    public List<Guid> Also { get; set; } = [];
    public RestoreStatus Status { get; set; }
    public int Percent { get; set; }
    public string Stage { get; set; } = "";
    public string? Error { get; set; }
    public DateTimeOffset Created { get; set; }

    /// <summary>Time spent on it so far.</summary>
    public double Seconds { get; set; }

    /// <summary>For clips and projects: what to make, as it was when the work was asked for.</summary>
    public Guid? ProjectId { get; set; }
    public string? Plan { get; set; }
    public Timelines.Quality Quality { get; set; } = Timelines.Quality.Standard;

    /// <summary>How much there is to make; with the time it took this tells how long the next one will take.</summary>
    public double Work { get; set; }
    public Guid? ResultId { get; set; }
    public Video? Result { get; set; }
    public DateTimeOffset? Ended { get; set; }
}

/// <summary>A timeline someone is working on. It only refers to videos, sounds and pictures of the library.</summary>
public sealed class Project
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>The timeline, and what it was before the last changes.</summary>
    public string Data { get; set; } = "";
    public List<string> Before { get; set; } = [];
    public int Version { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Changed { get; set; }
}

/// <summary>Sounds and pictures are for projects. They are kept, shared and backed up like videos.</summary>
public enum VideoKind { Video, Sound, Picture }

/// <summary>What is known about the cars that pass in a video. Its pictures and shots are in the video's folder, under "cars".</summary>
public sealed class CarProject
{
    public Guid VideoId { get; set; }

    /// <summary>Size of the grid of blocks in which movement was measured, and samples a second.</summary>
    public int Rows { get; set; }
    public int Columns { get; set; }
    public double Rate { get; set; }

    public int Top { get; set; }
    public int Bottom { get; set; }
    public int Left { get; set; }
    public int Right { get; set; }

    /// <summary>In blocks: how far something must travel to count as a car, and how far it can jump between two samples.</summary>
    public int MinTravel { get; set; }
    public int MaxJump { get; set; }

    /// <summary>Changes when the picture of the road is made again.</summary>
    public long Version { get; set; }
    public string Shots { get; set; } = "[]";

    public List<Cars.CarShot> ReadShots() => System.Text.Json.JsonSerializer.Deserialize<List<Cars.CarShot>>(Shots)!;
    public void SaveShots(List<Cars.CarShot> shots) => Shots = System.Text.Json.JsonSerializer.Serialize(shots);
}

/// <summary>Lets a program, such as Claude, act for an account.</summary>
public sealed class AccessToken
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public string Name { get; set; } = "";
    public string Hash { get; set; } = "";

    /// <summary>False means the token can only look.</summary>
    public bool CanChange { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? LastUsed { get; set; }
}

public sealed class Invite
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTimeOffset Expires { get; set; }
}
