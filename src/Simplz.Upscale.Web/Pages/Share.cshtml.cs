using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Pages;

public sealed class ShareModel(AppDb db, Access access) : PageModel
{
    private static readonly PasswordHasher<ShareLink> Hasher = new();

    public ShareLink? Link { get; private set; }
    public PlayerModel? Player { get; private set; }
    public bool Wrong { get; private set; }

    public async Task OnGetAsync(string token)
    {
        if (!await LoadAsync(token) || !access.IsUnlocked(HttpContext, Link!)) return;
        Player = new PlayerModel(access.LinkTicket(HttpContext, Link!), Link!.AllowDownload, Link.Watermark ? Link.Label : null, Link.Video!.Is360);
        await db.Links.Where(l => l.Id == Link.Id).ExecuteUpdateAsync(s =>
            s.SetProperty(l => l.Views, l => l.Views + 1).SetProperty(l => l.LastViewed, DateTimeOffset.UtcNow));
    }

    public async Task<IActionResult> OnPostAsync(string token, string? password)
    {
        if (!await LoadAsync(token)) return Page();
        if (Link!.PasswordHash is { } hash && Hasher.VerifyHashedPassword(Link, hash, password ?? "") == PasswordVerificationResult.Failed)
        {
            Wrong = true;
            return Page();
        }
        access.Unlock(HttpContext, Link);
        return Redirect($"/s/{token}");
    }

    private async Task<bool> LoadAsync(string token)
    {
        var link = await db.Links.AsNoTracking().Include(l => l.Video).ThenInclude(v => v!.Owner).FirstOrDefaultAsync(l => l.Token == token);
        if (link is not null && link.IsActive(DateTimeOffset.UtcNow) && link.Video!.Status == VideoStatus.Ready && !link.Video.Owner!.IsSuspended) Link = link;
        else Response.StatusCode = StatusCodes.Status404NotFound;
        return Link is not null;
    }
}
