using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web.Pages;

/// <summary>What the list of jobs shows, for one video or for the whole library.</summary>
public sealed record JobsView(List<RestoreJob> Jobs, WorkerState Worker, bool ShowVideo, Credits.Balance Balance);

public sealed class JobsModel(AppDb db, WorkerState worker, Library library, Credits credits) : PageModel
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
        View = new JobsView([.. open, .. ended], worker, true, await credits.BalanceAsync(me));
    }
}
