using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web;

/// <summary>
/// Processing minutes and storage limits. Every account gets a monthly allowance; extra minutes, given by an admin or
/// earned with referrals, are used after it and do not expire. A job that has started always finishes: what it uses
/// beyond the balance becomes a debt.
/// </summary>
public sealed class Credits(AppDb db)
{
    public const int Unlimited = -1;

    /// <summary>LimitGB is empty when the account has no limit. Only files in the app's own storage count.</summary>
    public sealed record Space(int? LimitGB, long Used)
    {
        public bool Fits(long more) => LimitGB is not { } gb || Used + more <= gb * (1L << 30);
        public bool IsFull => LimitGB is { } gb && Used >= gb * (1L << 30);
    }

    /// <summary>Limit is empty when the account has no limit.</summary>
    public sealed record Balance(int? Limit, decimal UsedThisMonth, decimal Extra)
    {
        public decimal Left => Math.Max(0, (Limit ?? 0) - UsedThisMonth) + Extra;
        public bool CanStart => Limit is null || Left > 0;
    }

    private static DateTimeOffset MonthStart => new(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);

    public async Task<Policy> PolicyAsync(CancellationToken ct = default) => await db.Policies.FirstOrDefaultAsync(ct) ?? new Policy();

    public static int? MinutesLimit(AppUser user, Policy policy) =>
        !policy.CreditsEnabled ? null : Limit(user.MonthlyMinutes, user.IsAdmin ? null : policy.MonthlyMinutes);

    /// <summary>Storage that was bought comes on top of the account's own or the general limit.</summary>
    public static int? StorageLimit(AppUser user, Policy policy, int bought) => Limit(user.StorageGB, user.IsAdmin ? null : policy.StorageGB) + bought;

    public async Task<Space> SpaceAsync(string userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var bought = await db.Purchases.Where(p => p.UserId == userId && p.Kind == OfferKind.Storage && p.Status == PurchaseStatus.Active).SumAsync(p => p.Amount, ct);
        return new Space(StorageLimit(user, await PolicyAsync(ct), bought),
            await db.Videos.Where(v => v.OwnerId == userId && v.StorageId == null).SumAsync(v => v.Size, ct));
    }

    private static int? Limit(int? own, int? general) => own switch { null => general, < 0 => null, _ => own };

    public async Task<Balance> BalanceAsync(string userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var month = MonthStart;
        var mine = db.Credits.Where(c => c.UserId == userId);
        return new Balance(MinutesLimit(user, await PolicyAsync(ct)),
            await mine.Where(c => c.Created >= month).SumAsync(c => c.FromAllowance, ct), await mine.SumAsync(c => c.Extra, ct));
    }

    /// <summary>Records the time an edit took. An edit that failed costs nothing.</summary>
    public async Task ChargeAsync(EditJob job, string owner, CancellationToken ct = default)
    {
        await using var change = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(7202)", ct);
        if (await db.Credits.AnyAsync(c => c.JobId == job.Id, ct)) return;
        var what = job.ProjectId is { } project ? await db.Projects.Where(p => p.Id == project).Select(p => p.Title).FirstOrDefaultAsync(ct) : await db.Videos.Where(v => v.Id == job.VideoId).Select(v => v.Title).FirstOrDefaultAsync(ct);
        await RecordAsync(job.Id, owner, job.Seconds, job.Status == RestoreStatus.Failed, $"{Cars.CarSteps.Name(job.Kind)}: “{what}”", ct);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
    }

    public sealed record Line(CreditEntry Entry, string What);

    /// <summary>The last changes of the balance, each with what it was for.</summary>
    public async Task<List<Line>> HistoryAsync(string userId, int most)
    {
        var entries = await db.Credits.AsNoTracking().Where(c => c.UserId == userId).OrderByDescending(c => c.Created).Take(most).ToListAsync();
        var jobs = entries.Select(e => e.JobId).OfType<Guid>().ToList();
        var titles = await db.Jobs.Where(j => jobs.Contains(j.Id)).Select(j => new { j.Id, j.Video!.Title, Preview = j.PreviewAt != null }).ToDictionaryAsync(j => j.Id);
        return [.. entries.Select(e => new Line(e, e.JobId is null || e.Note != "" ? e.Note
            : titles.TryGetValue(e.JobId.Value, out var job) ? $"{(job.Preview ? "Preview of restoring" : "Restoring")} “{job.Title}”" : "Restoring a deleted video"))];
    }

    private async Task RecordAsync(Guid jobId, string owner, double seconds, bool free, string note, CancellationToken ct)
    {
        var minutes = Math.Ceiling((decimal)seconds / 6) / 10;
        if (minutes <= 0) return;
        var entry = new CreditEntry { Id = Guid.NewGuid(), UserId = owner, JobId = jobId, Minutes = minutes, Note = note, Created = DateTimeOffset.UtcNow };
        if ((await PolicyAsync(ct)).CreditsEnabled && !free)
        {
            var balance = await BalanceAsync(owner, ct);
            entry.FromAllowance = balance.Limit is { } limit ? Math.Min(minutes, Math.Max(0, limit - balance.UsedThisMonth)) : minutes;
            entry.Extra = entry.FromAllowance - minutes;
        }
        db.Credits.Add(entry);
    }

    /// <summary>Records the time a job took, once. Jobs that failed are recorded but cost nothing.</summary>
    public async Task SettleAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var change = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(7202)", ct);
        var job = await db.Jobs.AsNoTracking().Include(j => j.Video).FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null || await db.Credits.AnyAsync(c => c.JobId == jobId, ct)) return;

        var owner = job.Video!.OwnerId;
        await RecordAsync(jobId, owner, job.Seconds, job.Status == RestoreStatus.Failed, "", ct);
        if (job is { Status: RestoreStatus.Done, PreviewAt: null }) await RewardAsync(owner, ct);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
    }

    /// <summary>Whoever invited this account earns minutes when its first whole video is finished.</summary>
    private async Task RewardAsync(string userId, CancellationToken ct)
    {
        var policy = await PolicyAsync(ct);
        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        if (!policy.ReferralsEnabled || user.ReferredById is not { } by || user.ReferralRewarded) return;
        user.ReferralRewarded = true;
        if (policy.ReferrerMinutes > 0) Give(by, policy.ReferrerMinutes, "Someone you invited restored their first video");
    }

    /// <summary>Adds extra minutes, or takes them away. The caller saves.</summary>
    public void Give(string userId, decimal minutes, string note) => db.Credits.Add(new CreditEntry
    {
        Id = Guid.NewGuid(), UserId = userId, Extra = minutes, Note = note, Created = DateTimeOffset.UtcNow
    });

    /// <summary>Finds who a referral code belongs to, when it may still be used.</summary>
    public async Task<AppUser?> ReferrerAsync(string? code)
    {
        var policy = await PolicyAsync();
        if (!policy.ReferralsEnabled || string.IsNullOrEmpty(code)) return null;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.ReferralCode == code);
        return user is not null && !user.IsSuspended && await db.Users.CountAsync(u => u.ReferredById == user.Id) < policy.MaxReferrals ? user : null;
    }
}
