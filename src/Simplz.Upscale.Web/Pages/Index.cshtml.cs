using Microsoft.AspNetCore.Mvc;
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

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Album { get; set; }
    [BindProperty(SupportsGet = true)] public string? Person { get; set; }
    [BindProperty(SupportsGet = true)] public string? Sort { get; set; }
    public List<string> Albums { get; private set; } = [];
    public List<string> People { get; private set; } = [];
    public bool IsEmpty { get; private set; }
    public bool IsFiltered => !string.IsNullOrWhiteSpace(Q) || !string.IsNullOrEmpty(Album) || !string.IsNullOrEmpty(Person);

    public async Task OnGetAsync()
    {
        var me = Access.UserId(User);
        var now = DateTimeOffset.UtcNow;
        IsEmpty = !await db.Videos.AnyAsync(v => v.OwnerId == me && !v.IsPreview);
        var tags = await db.Videos.Where(v => v.OwnerId == me).SelectMany(v => v.Tags).Select(t => new { t.Kind, t.Name }).Distinct().OrderBy(t => t.Name).ToListAsync();
        Albums = [.. tags.Where(t => t.Kind == TagKind.Album).Select(t => t.Name)];
        People = [.. tags.Where(t => t.Kind == TagKind.Person).Select(t => t.Name)];

        var query = Library.Search(db.Videos, Q);
        if (!string.IsNullOrEmpty(Album)) query = query.Where(v => v.Tags.Any(t => t.Kind == TagKind.Album && t.Name == Album));
        if (!string.IsNullOrEmpty(Person)) query = query.Where(v => v.Tags.Any(t => t.Kind == TagKind.Person && t.Name == Person));
        // Videos without a date go last either way.
        query = Sort switch
        {
            "oldest" => query.OrderBy(v => v.Taken == null).ThenBy(v => v.Taken).ThenBy(v => v.Title),
            "newest" => query.OrderBy(v => v.Taken == null).ThenByDescending(v => v.Taken).ThenBy(v => v.Title),
            "title" => query.OrderBy(v => v.Title),
            _ => query.OrderByDescending(v => v.Created)
        };
        var mine = await query.AsNoTracking().Include(v => v.Links).Include(v => v.Grants).AsSplitQuery()
            .Where(v => v.OwnerId == me && !v.IsPreview && (v.SourceId == null || v.Status != VideoStatus.Uploading)).ToListAsync();
        Mine = [.. mine.Select(v =>
        {
            var shares = v.Links.Count(l => l.IsActive(now)) + v.Grants.Count;
            return new Card(v, access.UserTicket(HttpContext, v.Id), (v.Taken is null ? "" : v.Taken + " · ") + (shares == 0 ? "Private" : shares == 1 ? "1 share" : $"{shares} shares"));
        })];

        if (!string.IsNullOrEmpty(Album) || !string.IsNullOrEmpty(Person)) return; // those are the owner's own notes
        var pattern = Library.Like(Q ?? "");
        var shared = await db.Videos.AsNoTracking().Include(v => v.Owner)
            .Where(v => v.Status == VideoStatus.Ready && v.Grants.Any(g => g.UserId == me) && EF.Functions.ILike(v.Title, pattern)).OrderByDescending(v => v.Created).ToListAsync();
        Shared = [.. shared.Select(v => new Card(v, access.UserTicket(HttpContext, v.Id), $"From {v.Owner!.DisplayName}"))];
    }
}
