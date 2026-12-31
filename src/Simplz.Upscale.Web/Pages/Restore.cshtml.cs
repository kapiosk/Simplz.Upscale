using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web.Pages;

public sealed class RestoreModel(AppDb db, WorkerState worker, Library library, Credits credits) : PageModel
{
    public Video Video { get; private set; } = null!;
    public List<RestoreJob> Jobs { get; private set; } = [];
    public JobsView View => new(Jobs, worker, false, Balance);
    public Credits.Balance Balance { get; private set; } = null!;
    public string? Error { get; private set; }
    public int At { get; private set; }
    public int LastStart => (int)Math.Max(0, Video.Duration - WorkerApi.PreviewSeconds);
    public RestoreSettings Look => Settings with { Redraw = false };
    public bool Custom => Look != RestoreSettings.Tape && Look != RestoreSettings.Film && Look != RestoreSettings.UpscaleOnly;
    public bool CanRedraw => worker.HasSharpener || !worker.IsConnected;

    [BindProperty] public RestoreSettings Settings { get; set; } = RestoreSettings.Tape;

    public string Json(RestoreSettings settings) => JsonSerializer.Serialize(settings);

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var id = Guid.Parse((string)RouteData.Values["id"]!);
        var me = Access.UserId(User);
        if (await db.Videos.FirstOrDefaultAsync(v => v.Id == id && v.OwnerId == me && !v.IsPreview && v.Status == VideoStatus.Ready) is not { } video)
        {
            context.Result = NotFound();
            return;
        }
        Video = video;
        At = (int)Math.Min(LastStart, video.Duration * 0.3);
        Jobs = await db.Jobs.AsNoTracking().Include(j => j.Result).Where(j => j.VideoId == id).OrderByDescending(j => j.Created).Take(30).ToListAsync();
        Balance = await credits.BalanceAsync(me);
        await next();
    }

    public void OnGet(Guid? from)
    {
        if (Jobs.Find(j => j.Id == from) is not { } job) return;
        Settings = job.Settings;
        if (job.PreviewAt is { } at) At = (int)at;
    }

    public PartialViewResult OnGetJobs() => Partial("_Jobs", View);

    public Task<IActionResult> OnPostPreviewAsync(int at) => AddAsync(Math.Clamp(at, 0, LastStart));

    public Task<IActionResult> OnPostFullAsync() => AddAsync(null);

    private async Task<IActionResult> AddAsync(int? previewAt)
    {
        At = previewAt ?? At;
        try
        {
            if (!ModelState.IsValid) throw new Library.RuleException("One of the settings is outside its range.");
            var job = await library.AddJobAsync(Video, Settings, previewAt);
            return RedirectToPage(new { Video.Id, from = job.Id });
        }
        catch (Library.RuleException e)
        {
            Error = e.Message;
            return Page();
        }
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid job)
    {
        await library.CancelJobAsync(job, Video.OwnerId);
        return RedirectToPage(new { Video.Id });
    }
}
