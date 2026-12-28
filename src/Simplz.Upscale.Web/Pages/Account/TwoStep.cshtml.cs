using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using QRCoder;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class TwoStepModel(UserManager<AppUser> users, SignInManager<AppUser> signIn) : PageModel
{
    private AppUser _user = null!;

    public bool IsOn { get; private set; }
    public int CodesLeft { get; private set; }
    public string Key { get; private set; } = "";
    public string QrPath { get; private set; } = "";
    public int QrSize { get; private set; }
    public List<string> RecoveryCodes { get; private set; } = [];
    public string? Error { get; private set; }

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (await users.GetUserAsync(User) is not { } user)
        {
            context.Result = Challenge();
            return;
        }
        _user = user;
        Response.Headers.CacheControl = "no-store"; // the page shows secrets
        await next();
    }

    public Task<PageResult> OnGetAsync() => ShowAsync();

    public async Task<IActionResult> OnPostOnAsync(string? code)
    {
        if (_user.TwoFactorEnabled) return RedirectToPage();
        if (!await users.VerifyTwoFactorTokenAsync(_user, TokenOptions.DefaultAuthenticatorProvider, (code ?? "").Replace(" ", "")))
        {
            Error = "That code is not right. Check that the time on your phone is set automatically, and try the newest code.";
            return await ShowAsync();
        }
        await users.SetTwoFactorEnabledAsync(_user, true);
        await signIn.RefreshSignInAsync(_user);
        return await NewCodesAsync();
    }

    public async Task<IActionResult> OnPostCodesAsync(string? password) => await IsPasswordAsync(password) ? await NewCodesAsync() : await ShowAsync();

    public async Task<IActionResult> OnPostOffAsync(string? password)
    {
        if (!await IsPasswordAsync(password)) return await ShowAsync();
        await TurnOffAsync(users, _user);
        await signIn.RefreshSignInAsync(_user);
        return RedirectToPage();
    }

    /// <summary>Also forgets the key, so that turning it on again starts with a new one.</summary>
    public static async Task TurnOffAsync(UserManager<AppUser> users, AppUser user)
    {
        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
    }

    private async Task<bool> IsPasswordAsync(string? password)
    {
        if (_user.TwoFactorEnabled && await users.CheckPasswordAsync(_user, password ?? "")) return true;
        Error = "That password is not right.";
        return false;
    }

    private async Task<PageResult> NewCodesAsync()
    {
        RecoveryCodes = [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(_user, 10) ?? []];
        return await ShowAsync();
    }

    private async Task<PageResult> ShowAsync()
    {
        IsOn = _user.TwoFactorEnabled;
        if (IsOn)
        {
            CodesLeft = await users.CountRecoveryCodesAsync(_user);
            return Page();
        }
        if (string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(_user))) await users.ResetAuthenticatorKeyAsync(_user);
        Key = (await users.GetAuthenticatorKeyAsync(_user))!;
        using var qr = QRCodeGenerator.GenerateQrCode($"otpauth://totp/Simplz.Upscale:{Uri.EscapeDataString(_user.Email!)}?secret={Key}&issuer=Simplz.Upscale", QRCodeGenerator.ECCLevel.M);
        var path = new StringBuilder();
        QrSize = qr.ModuleMatrix.Count;
        for (var y = 0; y < QrSize; y++)
            for (var x = 0; x < QrSize; x++)
                if (qr.ModuleMatrix[y][x]) path.Append($"M{x} {y}h1v1h-1z");
        QrPath = path.ToString();
        return Page();
    }
}
