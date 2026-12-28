using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Pages.Account;

/// <summary>What the account may use, and what it can buy on top.</summary>
public sealed class PlanModel(AppDb db, Credits credits, Payments payments) : PageModel
{
    public Credits.Balance Balance { get; private set; } = null!;
    public Credits.Space Space { get; private set; } = null!;
    public bool OwnStorage { get; private set; }
    public List<Offer> Offers { get; private set; } = [];
    public List<Purchase> Purchases { get; private set; } = [];
    public Payments Payments => payments;
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(Guid? paid, CancellationToken ct)
    {
        var me = Access.UserId(User);
        Purchases = await db.Purchases.AsNoTracking().Where(p => p.UserId == me && p.Status != PurchaseStatus.Abandoned).OrderByDescending(p => p.Created).Take(50).ToListAsync(ct);
        if (payments.IsReady)
            foreach (var purchase in Purchases.Where(p => p.Status is PurchaseStatus.Pending or PurchaseStatus.Active or PurchaseStatus.Unpaid)) await payments.RefreshAsync(purchase, ct);
        if (Purchases.Find(p => p.Id == paid) is { } done)
            Message = done.Status is PurchaseStatus.Paid or PurchaseStatus.Active ? $"Thank you. {Payments.Describe(done.Kind, done.Amount)} added."
                : "The payment has not arrived yet. This page shows it as soon as it does.";
        // An unfinished payment is only worth showing right after coming back from paying.
        Purchases.RemoveAll(p => p.Status == PurchaseStatus.Abandoned || (p.Status == PurchaseStatus.Pending && p.Id != paid));

        Balance = await credits.BalanceAsync(me, ct);
        Space = await credits.SpaceAsync(me, ct);
        OwnStorage = await Stores.CurrentAsync(db, me, ct) is not null;
        // Nobody should pay for something they have without limit.
        if (payments.IsReady)
            Offers = [.. (await db.Offers.AsNoTracking().OrderBy(o => o.PriceCents).ToListAsync(ct)).Where(o => o.Kind == OfferKind.Minutes ? Balance.Limit is not null : Space.LimitGB is not null)];
    }

    public async Task<IActionResult> OnPostBuyAsync(Guid offer, CancellationToken ct)
    {
        var me = Access.UserId(User);
        if (!payments.IsReady || await db.Offers.FindAsync([offer], ct) is not { } chosen || await db.Users.FindAsync([me], ct) is not { } user) return NotFound();
        try { return Redirect(await payments.BeginAsync(user, chosen, $"{Request.Scheme}://{Request.Host}", ct)); }
        catch (HttpRequestException)
        {
            Message = "The payment page could not be opened. Nothing was charged. Please try again later.";
            return RedirectToPage();
        }
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid purchase, CancellationToken ct)
    {
        var me = Access.UserId(User);
        if (await db.Purchases.AsNoTracking().FirstOrDefaultAsync(p => p.Id == purchase && p.UserId == me && p.SubscriptionId != null && p.Status != PurchaseStatus.Ended, ct) is not { } mine) return NotFound();
        try
        {
            await payments.CancelAsync(mine, ct);
            Message = "Cancelled. You will not be charged again, and you keep the storage until the end of the time you paid for.";
        }
        catch (HttpRequestException) { Message = "Stripe did not answer, so this is not cancelled yet. Please try again."; }
        return RedirectToPage();
    }
}
