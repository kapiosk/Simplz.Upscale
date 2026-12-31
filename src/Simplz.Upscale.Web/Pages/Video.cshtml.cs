using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;
using Simplz.Upscale.Web.Timelines;

namespace Simplz.Upscale.Web.Pages;

public sealed class VideoModel(AppDb db, SiteAddress address, Access access, Stores stores, Library library, Editor editor, Credits credits, Projects projects) : PageModel
{
    public Video Video { get; private set; } = null!;
    public bool IsOwner { get; private set; }
    public EditJob? Edit { get; private set; }
    public Video? OtherLens { get; private set; }
    public PlayerModel Player { get; private set; } = null!;
    public List<Project> Projects { get; private set; } = [];
    public double ClipMinutes { get; private set; }
    public string Facts => string.Join(" · ", ((string?[])[Video.Kind == VideoKind.Picture ? "Picture" : Show.Length(Video.Duration), Video.Kind == VideoKind.Sound ? "Sound" : $"{Video.Width} × {Video.Height}", Video.Is360 ? "360 video" : null, Show.Size(Video.Size)]).OfType<string>());

    [TempData] public string? Message { get; set; }

    public string UrlFor(ShareLink link) => $"{address.For(Request)}/s/{link.Token}";

    /// <summary>Loads the video for every request; anything that changes it needs its owner.</summary>
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var id = Guid.Parse((string)RouteData.Values["id"]!);
        var me = Access.UserId(User);
        var video = await db.Videos.Include(v => v.Source).Include(v => v.Tags).Include(v => v.Links).Include(v => v.Grants).ThenInclude(g => g.User).AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == id && (v.OwnerId == me || v.Grants.Any(g => g.UserId == me)));
        if (video is null || (video.OwnerId != me && !HttpMethods.IsGet(Request.Method)))
        {
            context.Result = NotFound();
            return;
        }
        Video = video;
        IsOwner = video.OwnerId == me;
        await next();
    }

    public async Task OnGetAsync()
    {
        if (IsOwner) (Edit, OtherLens) = (await Editor.OpenJobAsync(db, Video.Id), await Editor.OtherLensAsync(db, Video));
        if (IsOwner)
        {
            Projects = await db.Projects.AsNoTracking().Where(p => p.OwnerId == Video.OwnerId).OrderByDescending(p => p.Changed).ToListAsync();
            var around = Video.Is360 || Editor.IsLens(Video);
            ClipMinutes = await projects.EstimateAsync(60 * 30 * (around ? 3840.0 * 1920 : Video.Width * Video.Height) / 1e6);
        }
        var download = IsOwner || Video.Grants.Any(g => g.UserId == Access.UserId(User) && g.AllowDownload);
        Player = new PlayerModel(access.UserTicket(HttpContext, Video.Id), download, download ? null : User.Identity!.Name, Video.Is360);
    }

    public async Task<IActionResult> OnPostClipAsync(string? from, string? to, Quality quality, bool flat, Shape shape, int yaw, int pitch, int field = 90, int angle = 187)
    {
        try
        {
            if (!Times.TryRead(from, out var start) || !Times.TryRead(to, out var end)) throw new Library.RuleException("Write the times like 1:23.5.");
            await projects.ClipAsync(Video, start, end, quality, flat, shape, yaw, pitch, field, angle);
        }
        catch (Library.RuleException e) { Message = e.Message; }
        return RedirectToPage(new { Video.Id });
    }

    /// <summary>Puts this video into a new or an existing project and goes there.</summary>
    public async Task<IActionResult> OnPostProjectAsync(Guid? project)
    {
        try
        {
            if (project is not { } id) return Redirect($"/project/{(await projects.CreateAsync(Video.OwnerId, null, [Video.Id])).Id}");
            if (await projects.FindAsync(id, Video.OwnerId) is not { } known) return NotFound();
            var timeline = Timeline.Read(known.Data);
            Timelines.Projects.Add(timeline, Video, 0);
            await projects.SaveAsync(known, known.Version, null, timeline);
            return Redirect($"/project/{id}");
        }
        catch (Library.RuleException e) { Message = e.Message; return RedirectToPage(new { Video.Id }); }
    }

    public async Task<IActionResult> OnPostJoinAsync(int angle)
    {
        if (await Editor.OtherLensAsync(db, Video) is not { } other || angle is < 150 or > 220) return BadRequest();
        return await StartAsync(new EditJob { Kind = EditKind.Join360, OtherId = other.Id, LensAngle = angle });
    }

    public Task<IActionResult> OnPostMarkAsync() => StartAsync(new EditJob { Kind = EditKind.Mark360 });

    public async Task<IActionResult> OnPostStopEditAsync()
    {
        await Editor.CancelAsync(db, Video.Id);
        return RedirectToPage(new { Video.Id });
    }

    private async Task<IActionResult> StartAsync(EditJob job)
    {
        try { await editor.AddAsync(db, credits, Video, job); }
        catch (Library.RuleException e) { Message = e.Message; }
        return RedirectToPage(new { Video.Id });
    }

    public async Task<IActionResult> OnPostLinkAsync(string label, int days, string? password, bool watermark, bool download)
    {
        try { await library.AddLinkAsync(Video, label, days, password, watermark, download); }
        catch (Library.RuleException e) { Message = e.Message; }
        return RedirectToPage(new { Video.Id });
    }

    public async Task<IActionResult> OnPostUnlinkAsync(Guid share)
    {
        await db.Links.Where(l => l.Id == share && l.VideoId == Video.Id).ExecuteDeleteAsync();
        return RedirectToPage(new { Video.Id });
    }

    /// <summary>Suggestions while typing whom to share with.</summary>
    public async Task<IActionResult> OnGetPeopleAsync(string? q)
    {
        if (!IsOwner) return NotFound();
        Response.Headers.CacheControl = "no-store";
        var shared = Video.Grants.Select(g => g.UserId).ToHashSet();
        return new JsonResult((await library.FindPeopleAsync(Video.OwnerId, q, 8)).Select(u => new { name = u.DisplayName, email = u.Email, shared = shared.Contains(u.Id) }));
    }

    public async Task<IActionResult> OnPostGrantAsync(string email, bool download)
    {
        try { await library.ShareWithAsync(Video, email, download); }
        catch (Library.RuleException e) { Message = e.Message; }
        return RedirectToPage(new { Video.Id });
    }

    public async Task<IActionResult> OnPostRevokeAsync(string user)
    {
        await db.Grants.Where(g => g.VideoId == Video.Id && g.UserId == user).ExecuteDeleteAsync();
        return RedirectToPage(new { Video.Id });
    }

    public async Task<IActionResult> OnPostRenameAsync(string title)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200) return BadRequest();
        Video.Title = title.Trim();
        return await SaveAsync();
    }

    public async Task<IActionResult> OnPostDetailsAsync(string? taken, string? albums, string? people)
    {
        try { await library.DescribeAsync(Video, taken, (albums ?? "").Split(','), (people ?? "").Split(',')); }
        catch (Library.RuleException e) { Message = e.Message; }
        return RedirectToPage(new { Video.Id });
    }

    public string Names(TagKind kind) => string.Join(", ", Video.Tags.Where(t => t.Kind == kind).Select(t => t.Name).Order());

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        try { await DeleteFilesAsync(); }
        catch (Exception e) when (e is Amazon.Runtime.AmazonServiceException or HttpRequestException)
        {
            Message = "The storage did not answer, so nothing was deleted from the library. If the video is in your own bucket, check it on the Account page.";
            return RedirectToPage(new { Video.Id });
        }
        await using var change = await db.Database.BeginTransactionAsync();
        db.Deleted.Add(new DeletedVideo { Id = Video.Id, When = DateTimeOffset.UtcNow }); // its backup follows later
        await db.SaveChangesAsync();
        await db.Videos.Where(v => v.Id == Video.Id).ExecuteDeleteAsync();
        await change.CommitAsync();
        return Redirect(Video.IsPreview && Video.SourceId is { } source ? $"/restore/{source}" : "/");
    }

    private async Task DeleteFilesAsync()
    {
        if (Video.Status == VideoStatus.Uploading) await (await stores.OfAsync(Video)).AbortUploadAsync(Video.OriginalPath, Video.UploadHandle, HttpContext.RequestAborted);
        // Its short previews go too; finished restorations stay as videos of their own.
        foreach (var preview in await db.Videos.AsNoTracking().Where(v => v.SourceId == Video.Id && v.IsPreview).ToListAsync())
        {
            await (await stores.OfAsync(preview)).DeleteFolderAsync(preview.Folder, HttpContext.RequestAborted);
            await db.Videos.Where(v => v.Id == preview.Id).ExecuteDeleteAsync();
        }
        await (await stores.OfAsync(Video)).DeleteFolderAsync(Video.Folder, HttpContext.RequestAborted);
    }

    private async Task<IActionResult> SaveAsync()
    {
        await db.SaveChangesAsync();
        return RedirectToPage(new { Video.Id });
    }
}
