using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Mcp;

/// <summary>Signs in programs by a personal access token. Only the token's hash is stored.</summary>
public sealed class TokenAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AppDb db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AccessToken";
    public const string CanChange = "can-change";

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        var hash = Hash(header[7..].Trim());
        var token = await db.Tokens.AsNoTracking().FirstOrDefaultAsync(t => t.Hash == hash && (t.User!.LockoutEnd == null || t.User!.LockoutEnd < AppUser.SuspendedUntil));
        if (token is null) return AuthenticateResult.Fail("Unknown token");
        var now = DateTimeOffset.UtcNow;
        if (token.LastUsed is null || now - token.LastUsed > TimeSpan.FromMinutes(1))
            await db.Tokens.Where(t => t.Id == token.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsed, now));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, token.UserId)], SchemeName);
        if (token.CanChange) identity.AddClaim(new Claim(CanChange, "true"));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
