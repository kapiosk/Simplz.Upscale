using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Pages.Account;

/// <summary>The second step of signing in, for accounts that turned it on.</summary>
public sealed class CodeModel(SignInManager<AppUser> signIn, UserManager<AppUser> users) : PageModel
{
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync() => await signIn.GetTwoFactorAuthenticationUserAsync() is null ? RedirectToPage("Login") : Page();

    public async Task<IActionResult> OnPostAsync(string? code, string? returnUrl)
    {
        if (await signIn.GetTwoFactorAuthenticationUserAsync() is not { } user) return RedirectToPage("Login");
        code = (code ?? "").Replace(" ", "").Trim();
        var isDigits = code.Length == 6 && code.All(char.IsAsciiDigit);
        // Checked here too, because recovery codes do not look at the lockout themselves.
        var result = await users.IsLockedOutAsync(user) ? Microsoft.AspNetCore.Identity.SignInResult.LockedOut
            : isDigits ? await signIn.TwoFactorAuthenticatorSignInAsync(code, isPersistent: true, rememberClient: false)
            : await signIn.TwoFactorRecoveryCodeSignInAsync(code);
        if (result.Succeeded) return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
        if (!isDigits && !result.IsLockedOut) await users.AccessFailedAsync(user);
        Error = result.IsLockedOut ? "Too many wrong tries. Wait five minutes and try again." : "That code is not right. Codes change every 30 seconds.";
        return Page();
    }
}
