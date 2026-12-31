using Microsoft.AspNetCore.Identity;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web;

/// <summary>"reset-link &lt;email&gt;" on the server prints the link that an admin can also make on the People page, for when nobody can sign in there.</summary>
public static class ResetLink
{
    public static string Path(AppUser user, string code) => $"/account/reset?user={user.Id}&code={Uri.EscapeDataString(code)}";

    public static async Task<int> PrintAsync(IServiceProvider services, string email)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByEmailAsync(email) is not { } user)
        {
            Console.Error.WriteLine("There is no account with this email address.");
            return 1;
        }
        var site = services.GetRequiredService<IConfiguration>()["PublicUrl"]?.TrimEnd('/');
        Console.WriteLine($"{site}{Path(user, await users.GeneratePasswordResetTokenAsync(user))}");
        return 0;
    }
}
