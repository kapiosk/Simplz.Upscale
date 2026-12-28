using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class RegisterModel(AppDb db, UserManager<AppUser> users, SignInManager<AppUser> signIn, SetupCode setup, Credits credits) : PageModel
{
    public bool IsFirst { get; private set; }
    public string? Code { get; private set; }
    public string? Name { get; private set; }
    public string? Email { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(string? code)
    {
        Code = code;
        IsFirst = !await db.Users.AnyAsync();
    }

    public async Task<IActionResult> OnPostAsync(string? code, string? name, string? email, string? password)
    {
        (Code, Name, Email) = (code, name, email);
        // One sign-up at a time, so a code cannot be used twice.
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(7201)");
        IsFirst = !await db.Users.AnyAsync();

        AppUser? referrer = null;
        if (IsFirst)
        {
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code ?? ""), Encoding.UTF8.GetBytes(setup.Value)))
                return Fail("That setup code is not right. It is in the app's log or settings.");
        }
        else if (await db.Invites.Where(i => i.Code == code && i.Expires > DateTimeOffset.UtcNow).ExecuteDeleteAsync() == 0 && (referrer = await credits.ReferrerAsync(code)) is null)
            return Fail("That invite does not work any more. Ask for a new one.");

        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return Fail("Please enter your name.");
        var user = new AppUser { UserName = email, Email = email, DisplayName = name.Trim(), IsAdmin = IsFirst, ReferredById = referrer?.Id };
        var result = await users.CreateAsync(user, password ?? "");
        // Leaving without a commit gives the invite back.
        if (!result.Succeeded) return Fail(string.Join(" ", result.Errors.Where(e => e.Code != "DuplicateUserName").Select(e => e.Description)));

        if (referrer is not null && await credits.PolicyAsync() is { NewMemberMinutes: > 0 } policy)
        {
            credits.Give(user.Id, policy.NewMemberMinutes, "Welcome");
            await db.SaveChangesAsync();
        }

        await transaction.CommitAsync();
        await signIn.SignInAsync(user, isPersistent: true);
        return Redirect("/");
    }

    private PageResult Fail(string error)
    {
        Error = error;
        return Page();
    }
}
