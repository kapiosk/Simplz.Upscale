using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class ResetModel(UserManager<AppUser> users, AppDb db) : PageModel
{
    public string? Error { get; private set; }

    public async Task<IActionResult> OnPostAsync([FromQuery] string? user, [FromQuery] string? code, string? password)
    {
        var account = await users.FindByIdAsync(user ?? "");
        var result = account is null ? null : await users.ResetPasswordAsync(account, code ?? "", password ?? "");
        if (result is { Succeeded: true })
        {
            // A reset may follow a stolen account, so programs have to be connected again.
            await db.Tokens.Where(t => t.UserId == account!.Id).ExecuteDeleteAsync();
            return RedirectToPage("Login");
        }
        Error = result?.Errors.FirstOrDefault(e => e.Code != "InvalidToken")?.Description ?? "This link does not work any more. Ask for a new one.";
        return Page();
    }
}
