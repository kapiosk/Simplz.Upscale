using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Pages;

/// <summary>Turns a recording of passing cars into short shots, step by step.</summary>
public sealed class CarsModel(AppDb db, Editor editor, Credits credits, Stores stores, SiteAddress address) : PageModel
{
    public Video Video { get; private set; } = null!;
    public CarProject? Project { get; private set; }
    public List<CarShot> Shots { get; private set; } = [];
    public EditJob? Job { get; private set; }

    /// <summary>Other recordings whose shots can go into the same videos.</summary>
    public List<Video> Others { get; private set; } = [];
    public bool Busy => Job?.Status is RestoreStatus.Queued or RestoreStatus.Running;
    public bool CanStream => address.CanStream(Request);
    public string? PlayAt => address.PlayAt(Request);

    public List<CarShot> Used => [.. Shots.Where(s => !s.Out)];
    public int Missing => Used.Count(s => !s.Made);
    public int Changes => Used.Count(s => s.Made && Editor.Changed(s));

    [TempData] public string? Message { get; set; }

    public string File(string name, long version) => $"/cars/{Video.Id}/{name}?v={version}";
    public string Percent(int value, int of) => (100.0 * value / of).ToString("0.#", CultureInfo.InvariantCulture);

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
        Project = await db.Cars.FirstOrDefaultAsync(p => p.VideoId == id);
        Shots = Project?.ReadShots() ?? [];
        Job = await Editor.OpenJobAsync(db, id);
        // While a step runs it owns the list of cars; a change made here would be lost.
        if (Busy && HttpMethods.IsPost(Request.Method) && context.HandlerMethod?.Name != "Cancel")
        {
            TempData[nameof(Message)] = CarSteps.Wait; // the property itself is not saved from here
            context.Result = RedirectToPage(new { id });
            return;
        }
        await next();
    }

    public async Task OnGetAsync()
    {
        if (Editor.IsFinished(Shots)) Others = await Editor.OthersAsync(db, Video);
    }

    public IActionResult OnGetState() => new JsonResult(new { busy = Busy, percent = Job?.Percent ?? 0, left = Job is null ? null : TimeLeft.Of(Job), stage = Job?.Status == RestoreStatus.Queued ? "Waiting for its turn" : Job?.Stage });

    public Task<IActionResult> OnPostScanAsync() => StartAsync(EditKind.Scan);

    public async Task<IActionResult> OnPostFindAsync(double top, double bottom, double left, double right, int travel, int jump)
    {
        if (Project is null) return RedirectToPage(new { Video.Id });
        if (!ModelState.IsValid) return Say("One of the settings is not a number.");
        try { CarSteps.SetRoad(Project, left, top, right, bottom, travel, jump); }
        catch (Library.RuleException e) { return Say(e.Message); }
        await db.SaveChangesAsync();
        return await StartAsync(EditKind.Find);
    }

    /// <summary>Saves which finds are cars and what they are called.</summary>
    private async Task SaveChoicesAsync(int[] use)
    {
        foreach (var shot in Shots)
        {
            CarSteps.ChooseCar(shot, use.Contains(shot.Id), Request.Form[$"car-{shot.Id}"].ToString());
        }
        Project!.SaveShots(Shots);
        await db.SaveChangesAsync();
    }

    public async Task<IActionResult> OnPostSaveAsync(int[] use)
    {
        if (Project is not null) await SaveChoicesAsync(use);
        return Say("Saved.");
    }

    public async Task<IActionResult> OnPostMakeAsync(int[] use)
    {
        if (Project is null) return RedirectToPage(new { Video.Id });
        await SaveChoicesAsync(use);
        return Used.Count == 0 ? Say("Tick at least one car.") : Missing == 0 ? Say("Saved. Every shot is already made.") : await StartAsync(EditKind.Make);
    }

    /// <summary>Saves which plates and cards to blur. The page says which shots it showed, so that others are left alone.</summary>
    public async Task<IActionResult> OnPostBlurAsync(string[] blur, int[] shown)
    {
        if (Project is null) return RedirectToPage(new { Video.Id });
        foreach (var shot in Shots.Where(s => s.Made && shown.Contains(s.Id)))
            foreach (var track in shot.Tracks) CarSteps.ChoosePlate(shot, track, blur.Contains($"{shot.Id}-{track.Number}"));
        Project.SaveShots(Shots);
        await db.SaveChangesAsync();
        return Changes == 0 ? Say("Saved. Nothing needs to be blurred again.") : await StartAsync(EditKind.Blur);
    }

    public Task<IActionResult> OnPostExportAsync(bool together, Guid[] also) => StartAsync(EditKind.Export, together, also);

    public async Task<IActionResult> OnPostCancelAsync()
    {
        await Editor.CancelAsync(db, Video.Id);
        return RedirectToPage(new { Video.Id });
    }

    /// <summary>Removes the finds, pictures and shots. The recording and exported videos stay.</summary>
    public async Task<IActionResult> OnPostRemoveAsync()
    {
        await (await stores.OfAsync(Video)).DeleteFolderAsync(Video.Folder + "cars/", HttpContext.RequestAborted);
        await db.Cars.Where(p => p.VideoId == Video.Id).ExecuteDeleteAsync();
        Message = "Removed. The recording and the videos you added to the library are still there.";
        return RedirectToPage("/Video", new { Video.Id });
    }

    private async Task<IActionResult> StartAsync(EditKind kind, bool together = false, Guid[]? also = null)
    {
        try { await editor.AddAsync(db, credits, Video, new EditJob { Kind = kind, Together = together, Also = [.. also ?? []] }); }
        catch (Library.RuleException e) { Message = e.Message; }
        return RedirectToPage(new { Video.Id });
    }

    private RedirectToPageResult Say(string message)
    {
        Message = message;
        return RedirectToPage(new { Video.Id });
    }
}
