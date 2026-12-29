using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class MinutesModel(SiteAddress address, AppDb db, Credits credits) : PageModel
{
    public Credits.Balance Balance { get; private set; } = null!;
    public Policy Policy { get; private set; } = null!;
    public List<CreditEntry> Entries { get; private set; } = [];
    public Dictionary<Guid, string> Titles { get; private set; } = [];
    public string? ReferralUrl { get; private set; }
    public int Referred { get; private set; }

    public async Task OnGetAsync()
    {
        var me = Access.UserId(User);
        Policy = await credits.PolicyAsync();
        Balance = await credits.BalanceAsync(me);
        Entries = await db.Credits.AsNoTracking().Where(c => c.UserId == me).OrderByDescending(c => c.Created).Take(50).ToListAsync();
        var jobs = Entries.Where(e => e.JobId is not null).Select(e => e.JobId!.Value).ToList();
        Titles = await db.Jobs.Where(j => jobs.Contains(j.Id)).Select(j => new { j.Id, j.Video!.Title }).ToDictionaryAsync(j => j.Id, j => j.Title);
        if (!Policy.ReferralsEnabled) return;

        await db.Users.Where(u => u.Id == me && u.ReferralCode == null).ExecuteUpdateAsync(s => s.SetProperty(u => u.ReferralCode, Access.RandomToken()));
        var code = await db.Users.Where(u => u.Id == me).Select(u => u.ReferralCode).FirstAsync();
        ReferralUrl = $"{address.For(Request)}/account/register?code={code}";
        Referred = await db.Users.CountAsync(u => u.ReferredById == me);
    }
}
