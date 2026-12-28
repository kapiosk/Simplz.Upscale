using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web;

/// <summary>Lets the menu know who is an admin. Pages still check the database.</summary>
public sealed class AdminClaim(UserManager<AppUser> users, IOptions<IdentityOptions> options) : UserClaimsPrincipalFactory<AppUser>(users, options)
{
    public const string Name = "admin";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (user.IsAdmin) identity.AddClaim(new Claim(Name, "true"));
        return identity;
    }
}
