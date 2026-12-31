using System.ComponentModel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;
using Simplz.Upscale.Web.Timelines;

namespace Simplz.Upscale.Web.Mcp;

/// <summary>Projects, clips, adding files and processing minutes: the same as on the pages, always as the account that made the token.</summary>
[McpServerToolType]
public sealed class ProjectTools(SiteAddress address, AppDb db, Projects projects, Credits credits, Stores stores, IConfiguration config, IDataProtectionProvider protection, IHttpContextAccessor http)
{
    public sealed record PartInfo([property: Description("A video or picture of the user's library; left out = black background")] Guid? VideoId = null,
        [property: Description("Second of the video where the piece starts")] double From = 0,
        [property: Description("Second where it ends; left out = the end. For a picture or black background: how long it stays")] double? To = null,
        [property: Description("0.25 to 4; 1 is normal")] double Speed = 1, [property: Description("Percent, 0 to 200")] int Volume = 100,
        [property: Description("Seconds in which the piece before it dissolves into this one")] double Fade = 0,
        [property: Description("True fills the picture and cuts off what sticks out; false adds black bars")] bool Fill = false,
        [property: Description("360 video only: degrees to look to the right (left is negative), -180 to 180")] int Yaw = 0,
        [property: Description("360 video only: degrees to look up, -90 to 90")] int Pitch = 0,
        [property: Description("360 video only: how many degrees fit in the longest side, 30 to 140")] int Field = 90);
    public sealed record LayerInfo(LayerKind Kind, [property: Description("Second of the project where it starts")] double At, [property: Description("Seconds it lasts")] double Length = 5,
        [property: Description("The library item, for Video, Picture and Sound. Sound also takes the sound of a video")] Guid? VideoId = null,
        [property: Description("Second of that item where it starts")] double From = 0, [property: Description("For Text; may have several lines")] string Text = "",
        [property: Description("For Text, such as #ffffff")] string Colour = "#ffffff",
        [property: Description("Place of its middle in percent from the left")] int X = 50, [property: Description("Place of its middle in percent from the top")] int Y = 50,
        [property: Description("Percent: width of a video or picture (1 to 100), or height of a line of text (1 to 40; 7 suits a caption)")] int? Size = null,
        [property: Description("Percent, 0 is invisible")] int Opacity = 100, [property: Description("Percent, 0 to 200; left out = 100 for Sound and 0 for Video")] int? Volume = null,
        double FadeIn = 0, double FadeOut = 0);
    public sealed record ProjectSummary(Guid ProjectId, string Title, string Shape, string Length, int Pieces, int Layers, DateTimeOffset Changed, string Page);
    public sealed record PlacedPart(string StartsAt, string? Title, PartInfo Piece);
    public sealed record ProjectInfo(Guid ProjectId, int Version, string Title, Shape Shape, int LensAngle, double LengthSeconds, List<PlacedPart> Pieces, List<LayerInfo> Layers,
        double EstimatedMinutes, double EstimatedDraftMinutes, string? LastVideo, int Percent, string? Stage, string? TimeLeft, string? Error, Guid? ResultVideoId, string Page);
    public sealed record ClipStarted(string Message, double EstimatedMinutes);
    public sealed record MinutesInfo(bool HasLimit, decimal? MinutesLeft, decimal UsedThisMonth, List<MinutesLine> Recent, string Page);
    public sealed record MinutesLine(DateTimeOffset When, string What, decimal Minutes, bool Free);
    public sealed record UploadInfo(Guid VideoId, string PutUrl, string How);
    public enum View { same, flat }

    private const string Pieces = "The main row: pieces that follow each other in this order.";
    private const string Over = "Layers over the main row and sounds next to it, from the lowest to the highest.";

    private HttpContext Http => http.HttpContext!;
    private string Me => Access.UserId(Http.User);
    private string Url(string path) => $"{address.For(Http.Request)}{path}";

    [McpServerTool(Name = "cut_clip", Destructive = false, Idempotent = false, OpenWorld = false), Description(
        "Cuts one piece out of one of the user's own videos into a new video. From a 360 video, or one lens file of an Insta360 recording whose other lens is in the library too (no need to join them first), " +
        "it makes a 360 clip that YouTube and VLC let you look around in, or with view flat an ordinary video that looks in one direction. Uses processing minutes. Follow it with list_jobs.")]
    public async Task<ClipStarted> CutClip(Guid videoId, [Description("Second to start at")] double from, [Description("Second to stop at")] double to,
        [Description("same keeps a 360 video a 360 video")] View view = View.same,
        [Description("Draft is small and quick, Standard suits everything (360: 3840 x 1920), High is for 360 video in 5760 x 2880")] Quality quality = Quality.Standard,
        [Description("Shape of a flat clip from 360 video")] Shape shape = Shape.Wide,
        [Description("Degrees to turn to the right; for a 360 clip this becomes the front")] int yaw = 0, [Description("Degrees to look up, flat only")] int pitch = 0,
        [Description("Degrees that fit in the longest side, 30 to 140, flat only")] int field = 90, [Description("Degrees each lens sees, for lens files")] int lensAngle = 187)
    {
        LibraryTools.RequireChange(Http);
        var me = Me;
        var video = await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == videoId && v.OwnerId == me && !v.IsPreview) ?? throw new McpException("No video of yours has that id.");
        await LibraryTools.Try(async () => { await projects.ClipAsync(video, from, to, quality, view == View.flat, shape, yaw, pitch, field, lensAngle); return true; });
        var work = await db.Edits.Where(e => e.VideoId == videoId && e.Kind == EditKind.Clip).OrderByDescending(e => e.Created).Select(e => e.Work).FirstAsync();
        return new ClipStarted("Started. The clip will be a new, private video in the library.", await projects.EstimateAsync(work));
    }

    [McpServerTool(Name = "list_projects", ReadOnly = true, OpenWorld = false), Description("Lists the user's editing projects: timelines made of videos, pictures, text and sound.")]
    public async Task<List<ProjectSummary>> ListProjects()
    {
        var me = Me;
        return [.. (await db.Projects.AsNoTracking().Where(p => p.OwnerId == me).OrderByDescending(p => p.Changed).ToListAsync()).Select(p =>
        {
            var t = Timeline.Read(p.Data);
            return new ProjectSummary(p.Id, p.Title, t.Shape.ToString(), Pages.Show.Length(t.Length), t.Parts.Count, t.Layers.Count, p.Changed, Url($"/project/{p.Id}"));
        })];
    }

    [McpServerTool(Name = "get_project", ReadOnly = true, OpenWorld = false), Description("Shows one project: its pieces and layers, how many processing minutes its video will take, and how far the making of it is.")]
    public async Task<ProjectInfo> GetProject(Guid projectId) => await DescribeAsync(await MineAsync(projectId));

    [McpServerTool(Name = "create_project", Destructive = false, Idempotent = false, OpenWorld = false), Description(
        "Makes a new editing project from the user's own library. It only refers to the videos; nothing is changed or made until make_project_video. Costs nothing. Use look_at_video to find good moments.")]
    public async Task<ProjectInfo> CreateProject(string title, [Description(Pieces)] PartInfo[] pieces, [Description(Over)] LayerInfo[]? layers = null,
        [Description("Wide 16:9, Classic 4:3, Square, Tall for phones, or Around for 360 video, for which every piece must be 360 video")] Shape shape = Shape.Wide,
        [Description("Degrees each lens sees, for lens files of a 360 camera")] int lensAngle = 187)
    {
        LibraryTools.RequireChange(Http);
        var timeline = new Timeline { Shape = shape, LensAngle = lensAngle, Parts = await PartsAsync(pieces), Layers = LayersOf(layers ?? []) };
        return await DescribeAsync(await LibraryTools.Try(() => projects.CreateAsync(Me, title, timeline)));
    }

    [McpServerTool(Name = "change_project", Destructive = true, Idempotent = true, OpenWorld = false), Description(
        "Changes a project. What is left out stays as it is; pieces or layers that are given replace all pieces or all layers, so start from get_project. It can be taken back with undo_project_change.")]
    public async Task<ProjectInfo> ChangeProject(Guid projectId, [Description("The version from get_project, so that changes the user made meanwhile are not lost")] int version,
        string? title = null, Shape? shape = null, [Description(Pieces)] PartInfo[]? pieces = null, [Description(Over)] LayerInfo[]? layers = null, int? lensAngle = null)
    {
        LibraryTools.RequireChange(Http);
        var project = await MineAsync(projectId);
        var timeline = Timeline.Read(project.Data);
        (timeline.Shape, timeline.LensAngle) = (shape ?? timeline.Shape, lensAngle ?? timeline.LensAngle);
        if (pieces is not null) timeline.Parts = await PartsAsync(pieces);
        if (layers is not null) timeline.Layers = LayersOf(layers);
        return await DescribeAsync(await LibraryTools.Try(() => projects.SaveAsync(project, version, title, timeline)));
    }

    [McpServerTool(Name = "undo_project_change", Destructive = true, Idempotent = false, OpenWorld = false), Description("Takes back the last change of a project, up to 30 times in a row.")]
    public async Task<ProjectInfo> UndoProjectChange(Guid projectId)
    {
        LibraryTools.RequireChange(Http);
        var project = await MineAsync(projectId);
        return await DescribeAsync(await LibraryTools.Try(() => projects.UndoAsync(project)));
    }

    [McpServerTool(Name = "make_project_video", Destructive = false, Idempotent = false, OpenWorld = false), Description(
        "Makes the video of a project as a new, private video in the library. Make a Draft first and check it with look_at_video, then Standard. Uses processing minutes; get_project says about how many. Follow it with get_project.")]
    public async Task<ProjectInfo> MakeProjectVideo(Guid projectId, [Description("Draft is small and quick, Standard is 1080p (360: 3840 x 1920), High is 4K (360: 5760 x 2880)")] Quality quality = Quality.Draft)
    {
        LibraryTools.RequireChange(Http);
        var project = await MineAsync(projectId);
        await LibraryTools.Try(async () => { await projects.MakeAsync(project, quality); return true; });
        return await DescribeAsync(project);
    }

    [McpServerTool(Name = "stop_project_video", Destructive = true, Idempotent = true, OpenWorld = false), Description("Stops making the video of a project. Time already spent on it still counts.")]
    public async Task<string> StopProjectVideo(Guid projectId)
    {
        LibraryTools.RequireChange(Http);
        await MineAsync(projectId);
        return await projects.StopAsync(projectId) > 0 ? "Stopped." : throw new McpException("The video of this project is not being made.");
    }

    [McpServerTool(Name = "remove_project", Destructive = true, Idempotent = true, OpenWorld = false), Description("Removes a project for good. The videos it uses and the videos made from it stay. Ask the user first.")]
    public async Task<string> RemoveProject(Guid projectId)
    {
        LibraryTools.RequireChange(Http);
        var project = await MineAsync(projectId);
        await LibraryTools.Try(async () => { await projects.RemoveAsync(project); return true; });
        return "Removed.";
    }

    [McpServerTool(Name = "upload_file", Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Gives an address to send a file to, so that it becomes part of the user's library: a video, a sound (MP3, M4A, WAV, FLAC) or a picture (JPEG, PNG, WebP). Only useful when you can run commands where the file is; otherwise the user uploads it on the Library page.")]
    public async Task<UploadInfo> UploadFile(string fileName, [Description("Exact size of the file")] long sizeInBytes, CancellationToken ct = default)
    {
        LibraryTools.RequireChange(Http);
        var video = await LibraryTools.Try(() => Uploads.StartAsync(new Uploads.Start(fileName, sizeInBytes), Me, db, credits, stores, config, ct));
        return new UploadInfo(video.Id, Url($"/up/{Uploads.TicketFor(protection, video)}"),
            "Send the whole file with PUT, for example: curl -T FILE ADDRESS. The address works for 12 hours and for this file only; keep it private. Then wait until get_video says Ready.");
    }

    [McpServerTool(Name = "get_minutes", ReadOnly = true, OpenWorld = false), Description("Shows how many processing minutes the user has left and what the last ones were used for: restorations, clips, projects, 360 video and passing cars.")]
    public async Task<MinutesInfo> GetMinutes()
    {
        var me = Me;
        var balance = await credits.BalanceAsync(me);
        var lines = await credits.HistoryAsync(me, 30);
        return new MinutesInfo(balance.Limit is not null, balance.Limit is null ? null : balance.Left, balance.UsedThisMonth,
            [.. lines.Select(l => new MinutesLine(l.Entry.Created, l.What, l.Entry.JobId is null ? -l.Entry.Extra : l.Entry.Minutes, l.Entry is { FromAllowance: 0, Extra: 0 }))], Url("/account/minutes"));
    }

    // ---------------------------------------------------------------- helpers

    private async Task<Project> MineAsync(Guid id) => await projects.FindAsync(id, Me) ?? throw new McpException("No project of yours has that id.");

    private async Task<List<Part>> PartsAsync(PartInfo[] pieces)
    {
        var (me, ids) = (Me, pieces.Select(p => p.VideoId).OfType<Guid>().ToList());
        var lengths = await db.Videos.AsNoTracking().Where(v => ids.Contains(v.Id) && v.OwnerId == me).ToDictionaryAsync(v => v.Id, v => v.Duration);
        return [.. pieces.Select(p => new Part
        {
            VideoId = p.VideoId, From = p.From, To = p.To ?? (p.VideoId is { } id && lengths.TryGetValue(id, out var length) ? length : p.From + 4),
            Speed = p.Speed, Volume = p.Volume, Fade = p.Fade, Fill = p.Fill, Yaw = p.Yaw, Pitch = p.Pitch, Field = p.Field
        })];
    }

    private static List<Layer> LayersOf(LayerInfo[] layers) => [.. layers.Select(l => new Layer
    {
        Kind = l.Kind, At = l.At, Length = l.Length, VideoId = l.VideoId, From = l.From, Text = l.Text, Colour = l.Colour, X = l.X, Y = l.Y, Size = l.Size ?? (l.Kind == LayerKind.Text ? 7 : 30),
        Opacity = l.Opacity, Volume = l.Volume ?? (l.Kind == LayerKind.Sound ? 100 : 0), FadeIn = l.FadeIn, FadeOut = l.FadeOut
    })];

    private async Task<ProjectInfo> DescribeAsync(Project project)
    {
        var t = Timeline.Read(project.Data);
        var (sources, starts, job) = (await projects.SourcesAsync(t, project.OwnerId), t.Starts(), await projects.JobAsync(project.Id));
        return new ProjectInfo(project.Id, project.Version, project.Title, t.Shape, t.LensAngle, Math.Round(t.Length, 2),
            [.. t.Parts.Select((p, i) => new PlacedPart(Times.Write(starts[i]), p.VideoId is { } id ? sources.GetValueOrDefault(id)?.Title ?? "Deleted" : null,
                new PartInfo(p.VideoId, p.From, p.To, p.Speed, p.Volume, p.Fade, p.Fill, p.Yaw, p.Pitch, p.Field)))],
            [.. t.Layers.Select(l => new LayerInfo(l.Kind, l.At, l.Length, l.VideoId, l.From, l.Text, l.Colour, l.X, l.Y, l.Size, l.Opacity, l.Volume, l.FadeIn, l.FadeOut))],
            await projects.EstimateAsync(Projects.Work(t, Quality.Standard)), await projects.EstimateAsync(Projects.Work(t, Quality.Draft)),
            job is null ? null : $"{job.Quality}: {job.Status}", job?.Percent ?? 0, job?.Stage is "" ? null : job?.Stage, job is null ? null : TimeLeft.Of(job), job?.Error, job?.ResultId, Url($"/project/{project.Id}"));
    }
}
