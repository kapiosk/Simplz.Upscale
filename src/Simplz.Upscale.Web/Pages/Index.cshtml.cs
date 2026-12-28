using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Pages;

public sealed class IndexModel(AppDb db, Access access) : PageModel
{
    public sealed record Card(Video Video, string Ticket, string Note);

    public List<Card> Mine { get; private set; } = [];
    public List<Card> Shared { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var me = Access.UserId(User);
        var now = DateTimeOffset.UtcNow;
        var mine = await db.Videos.AsNoTracking().Include(v => v.Links).Include(v => v.Grants).AsSplitQuery()
            .Where(v => v.OwnerId == me && !v.IsPreview && (v.SourceId == null || v.Status != VideoStatus.Uploading)).OrderByDescending(v => v.Created).ToListAsync();
        Mine = [.. mine.Select(v =>
        {
            var shares = v.Links.Count(l => l.IsActive(now)) + v.Grants.Count;
            return new Card(v, access.UserTicket(HttpContext, v.Id), shares == 0 ? "Private" : shares == 1 ? "1 share" : $"{shares} shares");
        })];

        var shared = await db.Videos.AsNoTracking().Include(v => v.Owner)
            .Where(v => v.Status == VideoStatus.Ready && v.Grants.Any(g => g.UserId == me)).OrderByDescending(v => v.Created).ToListAsync();
        Shared = [.. shared.Select(v => new Card(v, access.UserTicket(HttpContext, v.Id), $"From {v.Owner!.DisplayName}"))];
    }
}
