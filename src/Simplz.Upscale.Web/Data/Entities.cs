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
    public int? StorageGB { get; set; }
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
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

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
