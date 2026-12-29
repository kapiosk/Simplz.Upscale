using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Pages;

public sealed class PeopleModel(AppDb db, SiteAddress address, UserManager<AppUser> users) : PageModel
{
    public bool IsAdmin { get; private set; }
    public List<AppUser> Users { get; private set; } = [];
    public List<Invite> Invites { get; private set; } = [];
    public string? ResetUrl { get; private set; }

    public string UrlFor(string path) => $"{address.For(Request)}{path}";

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var me = Access.UserId(User);
        IsAdmin = await db.Users.AnyAsync(u => u.Id == me && u.IsAdmin);
        if (!IsAdmin && !HttpMethods.IsGet(Request.Method))
        {
            context.Result = NotFound();
            return;
        }
        await next();
    }

    public async Task OnGetAsync()
    {
        if (!IsAdmin) return;
        Users = await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync();
        Invites = await db.Invites.AsNoTracking().Where(i => i.Expires > DateTimeOffset.UtcNow).OrderBy(i => i.Expires).ToListAsync();
    }

    public async Task<IActionResult> OnPostInviteAsync(string note)
    {
        if (string.IsNullOrWhiteSpace(note) || note.Length > 80) return BadRequest();
        db.Invites.Add(new Invite { Id = Guid.NewGuid(), Code = Access.RandomToken(), Note = note.Trim(), Expires = DateTimeOffset.UtcNow.AddDays(7) });
        await db.SaveChangesAsync();
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id)
    {
        await db.Invites.Where(i => i.Id == id).ExecuteDeleteAsync();
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostResetAsync(string id)
    {
        if (await users.FindByIdAsync(id) is not { } user) return NotFound();
        ResetUrl = UrlFor($"/account/reset?user={user.Id}&code={Uri.EscapeDataString(await users.GeneratePasswordResetTokenAsync(user))}");
        await OnGetAsync();
        return Page();
    }
}
