using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Timelines;

namespace Simplz.Upscale.Web.Pages;

public sealed class ProjectsModel(AppDb db, Projects projects, Access access) : PageModel
{
    public sealed record Card(Project Project, Timeline Timeline, string? Ticket);

    public List<Card> Cards { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync()
    {
        var me = Access.UserId(User);
        var ready = (await db.Videos.Where(v => v.OwnerId == me && v.Status == VideoStatus.Ready).Select(v => v.Id).ToListAsync()).ToHashSet();
        Cards = [.. (await db.Projects.AsNoTracking().Where(p => p.OwnerId == me).OrderByDescending(p => p.Changed).ToListAsync()).Select(p =>
        {
            var timeline = Timeline.Read(p.Data);
            return new Card(p, timeline, timeline.Used.Where(ready.Contains).Select(v => access.UserTicket(HttpContext, v)).FirstOrDefault());
        })];
    }

    /// <summary>Starts a project, with the ticked videos in it when it comes from the library.</summary>
    public async Task<IActionResult> OnPostAsync(string? title, Guid[] ids)
    {
        try { return Redirect($"/project/{(await projects.CreateAsync(Access.UserId(User), title, ids)).Id}"); }
        catch (Library.RuleException e) { Message = e.Message; return RedirectToPage(); }
    }
}
