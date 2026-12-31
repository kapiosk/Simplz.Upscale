using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web.Pages;

/// <summary>What the list of jobs shows, for one video or for the whole library.</summary>
public sealed record JobsView(List<RestoreJob> Jobs, WorkerState Worker, bool ShowVideo, Credits.Balance Balance, List<EditJob>? Edits = null, Dictionary<Guid, string>? Projects = null)
{
    /// <summary>Restorations and other work together, the newest first.</summary>
    public IEnumerable<object> Newest => Jobs.Select(j => (j.Created, Work: (object)j)).Concat((Edits ?? []).Select(e => (e.Created, Work: (object)e))).OrderByDescending(w => w.Created).Select(w => w.Work);
}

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

    /// <summary>The newest first, whatever kind of work it is. Unfinished work always shows, however old.</summary>
    private async Task LoadAsync()
    {
        const int most = 40;
        var me = Access.UserId(User);
        var jobs = db.Jobs.AsNoTracking().Include(j => j.Video).Include(j => j.Result).Where(j => j.Video!.OwnerId == me).OrderByDescending(j => j.Created);
        var steps = db.Edits.AsNoTracking().Include(e => e.Video).Where(e => e.Video!.OwnerId == me).OrderByDescending(e => e.Created);
        var restores = await jobs.Where(j => j.Status == RestoreStatus.Running || j.Status == RestoreStatus.Queued).ToListAsync();
        restores.AddRange(await jobs.Where(j => j.Status != RestoreStatus.Running && j.Status != RestoreStatus.Queued).Take(most).ToListAsync());
        var edits = await steps.Where(e => e.Status == RestoreStatus.Running || e.Status == RestoreStatus.Queued).ToListAsync();
        edits.AddRange(await steps.Where(e => e.Status != RestoreStatus.Running && e.Status != RestoreStatus.Queued).Take(most).ToListAsync());
        await db.Users.Where(u => u.Id == me).ExecuteUpdateAsync(s => s.SetProperty(u => u.JobsSeen, DateTimeOffset.UtcNow));
        View = new JobsView(restores, worker, true, await credits.BalanceAsync(me), edits, await db.Projects.Where(p => p.OwnerId == me).ToDictionaryAsync(p => p.Id, p => p.Title));
    }
}
