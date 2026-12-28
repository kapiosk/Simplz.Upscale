using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web.Pages;

/// <summary>For the first account. Shows amounts, never the titles of other people's videos.</summary>
public sealed class AdminModel(AppDb db, Credits credits, UserManager<AppUser> users, WorkerState worker, Payments payments, Backup backup) : PageModel
{
    public sealed record Person(AppUser User, int Videos, long Bytes, decimal Processed, Credits.Balance Balance, int? StorageLimit, string? InvitedBy);

    public sealed class PolicyForm
    {
        public bool CreditsEnabled { get; set; }
        [Range(0, 100000)] public int MonthlyMinutes { get; set; }
        [Range(0, 100000)] public int? StorageGB { get; set; }
        public bool ReferralsEnabled { get; set; }
        [Range(0, 10000)] public int NewMemberMinutes { get; set; }
        [Range(0, 10000)] public int ReferrerMinutes { get; set; }
        [Range(0, 1000)] public int MaxReferrals { get; set; }
    }

    public Policy Policy { get; private set; } = new();
    public List<Person> People { get; private set; } = [];
    public int Waiting { get; private set; }
    public int Running { get; private set; }
    public WorkerState Worker => worker;
    public Payments Payments => payments;
    public Backup Backup => backup;
    public List<Offer> Offers { get; private set; } = [];
    public int Subscriptions { get; private set; }
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public string Minutes(decimal minutes) => minutes.ToString("#,0.#", CultureInfo.InvariantCulture) + " min";

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var me = Access.UserId(User);
        if (await db.Users.AnyAsync(u => u.Id == me && u.IsAdmin)) await next();
        else context.Result = NotFound();
    }

    public async Task OnGetAsync()
    {
        Policy = await credits.PolicyAsync();
        var month = new DateTimeOffset(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var accounts = await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync();
        var names = accounts.ToDictionary(u => u.Id, u => u.DisplayName);
        var videos = await db.Videos.Where(v => !v.IsPreview).GroupBy(v => v.OwnerId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var bytes = await db.Videos.Where(v => v.StorageId == null).GroupBy(v => v.OwnerId).Select(g => new { g.Key, Sum = g.Sum(v => v.Size) }).ToDictionaryAsync(g => g.Key, g => g.Sum);
        var used = await db.Credits.Where(c => c.Created >= month).GroupBy(c => c.UserId)
            .Select(g => new { g.Key, Minutes = g.Sum(c => c.Minutes), Allowance = g.Sum(c => c.FromAllowance) }).ToDictionaryAsync(g => g.Key);
        var extra = await db.Credits.GroupBy(c => c.UserId).Select(g => new { g.Key, Sum = g.Sum(c => c.Extra) }).ToDictionaryAsync(g => g.Key, g => g.Sum);
        var bought = await db.Purchases.Where(p => p.Kind == OfferKind.Storage && p.Status == PurchaseStatus.Active).GroupBy(p => p.UserId)
            .Select(g => new { g.Key, Sum = g.Sum(p => p.Amount), Count = g.Count() }).ToDictionaryAsync(g => g.Key);
        Subscriptions = bought.Values.Sum(b => b.Count);
        Offers = await db.Offers.AsNoTracking().OrderBy(o => o.Kind).ThenBy(o => o.PriceCents).ToListAsync();
        People = [.. accounts.Select(u => new Person(u, videos.GetValueOrDefault(u.Id), bytes.GetValueOrDefault(u.Id), used.GetValueOrDefault(u.Id)?.Minutes ?? 0,
            new Credits.Balance(Credits.MinutesLimit(u, Policy), used.GetValueOrDefault(u.Id)?.Allowance ?? 0, extra.GetValueOrDefault(u.Id)),
            Credits.StorageLimit(u, Policy, bought.GetValueOrDefault(u.Id)?.Sum ?? 0), u.ReferredById is { } by ? names.GetValueOrDefault(by) : null))];
        Waiting = await db.Jobs.CountAsync(j => j.Status == RestoreStatus.Queued);
        Running = await db.Jobs.CountAsync(j => j.Status == RestoreStatus.Running);
    }

    public async Task<IActionResult> OnPostPolicyAsync([Bind(Prefix = "Policy")] PolicyForm form)
    {
        if (!ModelState.IsValid) return await RefuseAsync();
        var policy = await db.Policies.FirstOrDefaultAsync();
        if (policy is null) db.Policies.Add(policy = new Policy());
        (policy.CreditsEnabled, policy.MonthlyMinutes, policy.StorageGB) = (form.CreditsEnabled, form.MonthlyMinutes, form.StorageGB);
        (policy.ReferralsEnabled, policy.NewMemberMinutes, policy.ReferrerMinutes, policy.MaxReferrals) =
            (form.ReferralsEnabled, form.NewMemberMinutes, form.ReferrerMinutes, form.MaxReferrals);
        await db.SaveChangesAsync();
        return Saved("Saved.");
    }

    public async Task<IActionResult> OnPostLimitsAsync(string id, [Range(-1, 100000)] int? minutes, [Range(-1, 100000)] int? storage)
    {
        if (!ModelState.IsValid) return await RefuseAsync();
        if (await db.Users.FindAsync(id) is not { } user) return NotFound();
        (user.MonthlyMinutes, user.StorageGB) = (minutes, storage);
        await db.SaveChangesAsync();
        return Saved($"Limits of {user.DisplayName} saved.");
    }

    public async Task<IActionResult> OnPostGiveAsync(string id, [Range(-10000, 10000)] int minutes, [StringLength(100)] string? note)
    {
        if (!ModelState.IsValid || minutes == 0) return await RefuseAsync();
        if (await db.Users.FindAsync(id) is not { } user) return NotFound();
        credits.Give(id, minutes, string.IsNullOrWhiteSpace(note) ? "From the admin" : note.Trim());
        await db.SaveChangesAsync();
        return Saved($"{minutes} minutes {(minutes > 0 ? "given to" : "taken from")} {user.DisplayName}.");
    }

    public async Task<IActionResult> OnPostOfferAsync(OfferKind kind, [Range(1, 100000)] int amount, [Range(0.5, 10000)] decimal price)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(kind) || await db.Offers.CountAsync() >= 20) return await RefuseAsync();
        db.Offers.Add(new Offer { Id = Guid.NewGuid(), Kind = kind, Amount = amount, PriceCents = (int)Math.Round(price * 100) });
        await db.SaveChangesAsync();
        return Saved("Offer added.");
    }

    public async Task<IActionResult> OnPostRemoveOfferAsync(Guid id)
    {
        await db.Offers.Where(o => o.Id == id).ExecuteDeleteAsync();
        return Saved("Offer removed. Whoever already bought it keeps it.");
    }

    public async Task<IActionResult> OnPostOneStepAsync(string id)
    {
        if (await users.FindByIdAsync(id) is not { } user) return NotFound();
        await Account.TwoStepModel.TurnOffAsync(users, user);
        return Saved($"{user.DisplayName} can sign in with only the password.");
    }

    public async Task<IActionResult> OnPostSuspendAsync(string id, bool on)
    {
        if (await users.FindByIdAsync(id) is not { IsAdmin: false } user) return NotFound();
        await users.SetLockoutEnabledAsync(user, true);
        await users.SetLockoutEndDateAsync(user, on ? AppUser.SuspendedUntil : null);
        await users.UpdateSecurityStampAsync(user); // signs them out everywhere within a minute
        return Saved($"{user.DisplayName} {(on ? "is suspended." : "can sign in again.")}");
    }

    private RedirectToPageResult Saved(string message)
    {
        Message = message;
        return RedirectToPage();
    }

    private async Task<PageResult> RefuseAsync()
    {
        Error = "That was not saved: one of the numbers is missing or outside its range.";
        await OnGetAsync();
        return Page();
    }
}
