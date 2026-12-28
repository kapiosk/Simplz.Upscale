using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web.Media;

/// <summary>
/// Decides who may watch what. A page hands the player a ticket: a signed, short-lived address that only works
/// in the browser it was made for. Every request checks the ticket and the share again, so switching a share
/// off stops playback at once.
/// </summary>
public sealed class Access(AppDb db, IDataProtectionProvider protection)
{
    private const string ViewerCookie = "viewer";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);
    private readonly ITimeLimitedDataProtector _tickets = protection.CreateProtector("media-ticket").ToTimeLimitedDataProtector();
    private readonly ITimeLimitedDataProtector _unlocks = protection.CreateProtector("share-unlock").ToTimeLimitedDataProtector();

    public static string RandomToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(24));

    public string UserTicket(HttpContext http, Guid video) => Ticket(http, $"user|{video:N}|{UserId(http.User)}");

    public string LinkTicket(HttpContext http, ShareLink link) => Ticket(http, $"link|{link.VideoId:N}|{link.Id:N}");

    private string Ticket(HttpContext http, string subject)
    {
        // A page can make many tickets; on a first visit they must all get the same new cookie.
        if ((http.Request.Cookies[ViewerCookie] ?? http.Items[ViewerCookie] as string) is not { Length: 32 } viewer)
        {
            http.Items[ViewerCookie] = viewer = RandomToken();
            http.Response.Cookies.Append(ViewerCookie, viewer, CookieFor(http, "/"));
        }
        return _tickets.Protect($"{subject}|{viewer}", Lifetime);
    }

    /// <summary>Returns the video if this ticket still allows watching it, or downloading it.</summary>
    public async Task<Video?> OpenAsync(HttpContext http, string ticket, bool download)
    {
        string[] parts;
        try
        {
            parts = _tickets.Unprotect(ticket).Split('|');
        }
        catch (CryptographicException)
        {
            return null;
        }
        if (http.Request.Cookies[ViewerCookie] != parts[3]) return null;

        var videoId = Guid.Parse(parts[1]);
        if (parts[0] == "user")
            return UserId(http.User) == parts[2] ? await ForUserAsync(videoId, parts[2], download) : null;

        var linkId = Guid.Parse(parts[2]);
        var link = await db.Links.AsNoTracking().Include(l => l.Video).FirstOrDefaultAsync(l => l.Id == linkId && (l.Video!.Owner!.LockoutEnd == null || l.Video!.Owner!.LockoutEnd < AppUser.SuspendedUntil));
        return link is not null && link.IsActive(DateTimeOffset.UtcNow) && (!download || link.AllowDownload) ? link.Video : null;
    }

    public Task<Video?> ForUserAsync(Guid videoId, string userId, bool download) =>
        db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == videoId && (v.Owner!.LockoutEnd == null || v.Owner!.LockoutEnd < AppUser.SuspendedUntil) &&
            (v.OwnerId == userId || v.Grants.Any(g => g.UserId == userId && (!download || g.AllowDownload))));

    public bool IsUnlocked(HttpContext http, ShareLink link)
    {
        if (link.PasswordHash is null) return true;
        try
        {
            return http.Request.Cookies["unlock"] is { } value && _unlocks.Unprotect(value) == link.Id.ToString("N");
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public void Unlock(HttpContext http, ShareLink link) => http.Response.Cookies.Append("unlock",
        _unlocks.Protect(link.Id.ToString("N"), TimeSpan.FromHours(12)), CookieFor(http, $"/s/{link.Token}"));

    public static string UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

    private static CookieOptions CookieFor(HttpContext http, string path) =>
        new() { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = path };
}
