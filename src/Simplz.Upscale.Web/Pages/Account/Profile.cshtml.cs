using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Mcp;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class ProfileModel(UserManager<AppUser> users, SignInManager<AppUser> signIn, AppDb db, SiteAddress address) : PageModel
{
    public string? Message { get; private set; }
    public string? NewToken { get; private set; }
    public List<AccessToken> Tokens { get; private set; } = [];
    public string Command => $"claude mcp add --scope user --transport http simplz-upscale {address.For(Request)}/mcp --header \"Authorization: Bearer {NewToken}\"";

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        await LoadTokensAsync();
        await next();
    }

    private async Task LoadTokensAsync()
    {
        var me = Access.UserId(User);
        Tokens = await db.Tokens.AsNoTracking().Where(t => t.UserId == me).OrderByDescending(t => t.Created).ToListAsync();
    }

    public async Task<IActionResult> OnPostTokenAsync(string name, bool canChange)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || Tokens.Count >= 20) return BadRequest();
        var token = "su_" + Access.RandomToken();
        db.Tokens.Add(new AccessToken { Id = Guid.NewGuid(), UserId = Access.UserId(User), Name = name.Trim(), CanChange = canChange, Hash = TokenAuth.Hash(token), Created = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        NewToken = token;
        Response.Headers.CacheControl = "no-store";
        await LoadTokensAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostRemoveTokenAsync(Guid id)
    {
        var me = Access.UserId(User);
        await db.Tokens.Where(t => t.Id == id && t.UserId == me).ExecuteDeleteAsync();
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAsync(string? current, string? password)
    {
        if (await users.GetUserAsync(User) is not { } user) return Challenge();
        var result = await users.ChangePasswordAsync(user, current ?? "", password ?? "");
        if (result.Succeeded) await signIn.RefreshSignInAsync(user);
        Message = result.Succeeded ? "Password changed. Other devices are signed out." : string.Join(" ", result.Errors.Select(e => e.Description));
        return Page();
    }

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        await signIn.SignOutAsync();
        return RedirectToPage("Login");
    }
}
