using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class LoginModel(SignInManager<AppUser> signIn) : PageModel
{
    public string? Email { get; private set; }
    public string? Error { get; private set; }

    public async Task<IActionResult> OnPostAsync(string? email, string? password, string? returnUrl)
    {
        // The email is also the user name.
        var result = await signIn.PasswordSignInAsync(email ?? "", password ?? "", isPersistent: true, lockoutOnFailure: true);
        if (result.Succeeded) return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
        if (result.RequiresTwoFactor) return RedirectToPage("Code", new { returnUrl });
        Email = email;
        var suspended = result.IsLockedOut && await signIn.UserManager.FindByNameAsync(email ?? "") is { IsSuspended: true };
        Error = suspended ? "This account is suspended. Ask whoever runs this site." : result.IsLockedOut ? "Too many wrong tries. Wait five minutes and try again." : "That email and password do not match.";
        return Page();
    }
}
