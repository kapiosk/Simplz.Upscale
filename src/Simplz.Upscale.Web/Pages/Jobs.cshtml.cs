using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web.Pages;

/// <summary>What the list of jobs shows, for one video or for the whole library.</summary>
public sealed record JobsView(List<RestoreJob> Jobs, WorkerState Worker, bool ShowVideo, Credits.Balance Balance, List<EditJob>? Edits = null, Dictionary<Guid, string>? Projects = null);

public sealed class JobsModel(AppDb db, WorkerState worker, Library library, Credits credits, Timelines.Projects projects) : PageModel
{
    public JobsView View { get; private set; } = null!;

    public Task OnGetAsync() => LoadAsync();

    public async Task<PartialViewResult> OnGetListAsync()
    {
        await LoadAsync();
        return Partial("_Jobs", View);
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid job)
    {
        await library.CancelJobAsync(job, Access.UserId(User));
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostStopEditAsync(Guid video, Guid? project)
    {
        var me = Access.UserId(User);
        if (project is { } id) { if (await projects.FindAsync(id, me) is not null) await projects.StopAsync(id); }
        else if (await db.Videos.AnyAsync(v => v.Id == video && v.OwnerId == me)) await Editor.CancelAsync(db, video);
        return RedirectToPage();
    }

    /// <summary>Running first, then waiting in the order they will run, then the most recent finished ones.</summary>
    private async Task LoadAsync()
    {
        var me = Access.UserId(User);
        var mine = db.Jobs.AsNoTracking().Include(j => j.Video).Include(j => j.Result).Where(j => j.Video!.OwnerId == me);
        var open = await mine.Where(j => j.Status == RestoreStatus.Running || j.Status == RestoreStatus.Queued)
            .OrderBy(j => j.Status == RestoreStatus.Queued).ThenBy(j => j.PreviewAt == null).ThenBy(j => j.Created).ToListAsync();
        var ended = await mine.Where(j => j.Status != RestoreStatus.Running && j.Status != RestoreStatus.Queued)
            .OrderByDescending(j => j.Created).Take(30).ToListAsync();
        await db.Users.Where(u => u.Id == me).ExecuteUpdateAsync(s => s.SetProperty(u => u.JobsSeen, DateTimeOffset.UtcNow));
        // 360 video and passing cars: what is going on now, and what ended in the last day.
        var recent = DateTimeOffset.UtcNow.AddDays(-1);
        var edits = await db.Edits.AsNoTracking().Include(e => e.Video)
            .Where(e => e.Video!.OwnerId == me && (e.Status == RestoreStatus.Running || e.Status == RestoreStatus.Queued || e.Created > recent))
            .OrderBy(e => e.Status == RestoreStatus.Running ? 0 : e.Status == RestoreStatus.Queued ? 1 : 2).ThenByDescending(e => e.Created).Take(30).ToListAsync();
        View = new JobsView([.. open, .. ended], worker, true, await credits.BalanceAsync(me), edits, await db.Projects.Where(p => p.OwnerId == me).ToDictionaryAsync(p => p.Id, p => p.Title));
    }
}
