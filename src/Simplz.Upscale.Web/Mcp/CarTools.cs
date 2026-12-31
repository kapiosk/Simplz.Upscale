using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Mcp;

/// <summary>360 video and shots of passing cars: the same steps as on the page, always as the account that made the token.</summary>
[McpServerToolType]
public sealed class CarTools(SiteAddress address, AppDb db, Editor editor, Credits credits, Stores stores, IConfiguration config, IHttpContextAccessor http)
{
    public sealed record RoadInfo(double Left, double Top, double Right, double Bottom, double Travel, double Jump);
    public sealed record PlateInfo(int Number, string LooksLike, bool Blurred, bool BlurNext);
    public sealed record CarInfo(int CarId, string At, string? Name, bool Used, bool ShotMade, List<PlateInfo> Plates);
    public sealed record CarsInfo(Guid VideoId, string Title, string? Step, string? StepStatus, int Percent, string? Stage, string? TimeLeft, string? Error, RoadInfo? RoadPercent, List<CarInfo> Cars, string Next, string Page);
    public sealed record CarChoice([property: Description("From get_passing_cars")] int CarId,
        [property: Description("False when it is not a car or should be left out")] bool? Use = null,
        [property: Description("Name of the car. Shots with the same name become one video")] string? Name = null);
    public sealed record PlateChoice(int CarId, [property: Description("Number of the possible plate")] int Plate, bool Blur);
    public enum View { road, cars, plates, shot }

    private const string Ongoing = " It runs on the server; follow it with get_passing_cars.";
    private HttpContext Http => http.HttpContext!;

    [McpServerTool(Name = "make_360_video", Destructive = false, Idempotent = false, OpenWorld = false), Description(
        "Makes a 360 video as a new video in the library. For one lens of an Insta360 recording (VID_..._00_... or VID_..._10_... .insv, both in the library) it joins the two lenses. " +
        "For a video that already has the flat 2:1 shape of a 360 video it adds a copy that players recognise as one. Follow it with list_jobs.")]
    public async Task<string> Make360Video(Guid videoId, [Description("Degrees each lens sees, 150 to 220; change it by a few degrees when the edges do not meet")] int lensAngle = 187)
    {
        LibraryTools.RequireChange(Http);
        var video = await MineAsync(videoId);
        if (!Editor.IsLens(video))
        {
            if (video.Is360) throw new McpException("This is already marked as a 360 video.");
            if (video.Width != 2 * video.Height) throw new McpException("This video does not have the shape of a 360 video.");
            await StartAsync(video, new EditJob { Kind = EditKind.Mark360 });
            return "Started: adding a copy marked as 360 video.";
        }
        if (lensAngle is < 150 or > 220) throw new McpException("The angle must be between 150 and 220 degrees.");
        var other = await Editor.OtherLensAsync(db, video) ?? throw new McpException("The file of the other lens is not in the library, or not ready yet.");
        await StartAsync(video, new EditJob { Kind = EditKind.Join360, OtherId = other.Id, LensAngle = lensAngle });
        return "Started: joining the two lenses. This takes longer than the recording.";
    }

    [McpServerTool(Name = "get_passing_cars", ReadOnly = true, OpenWorld = false), Description(
        "Shows how far the work on passing cars in one of the user's own videos is: the running step, where the road is, the cars found, their possible plates, and what to do next.")]
    public async Task<CarsInfo> GetPassingCars(Guid videoId)
    {
        var video = await MineAsync(videoId);
        var project = await db.Cars.AsNoTracking().FirstOrDefaultAsync(p => p.VideoId == videoId);
        return Describe(video, project, project?.ReadShots() ?? [], await Editor.OpenJobAsync(db, videoId));
    }

    [McpServerTool(Name = "look_at_passing_cars", ReadOnly = true, OpenWorld = false), Description(
        "Shows pictures of the work on passing cars. road: a frame with movement in orange, to choose the road; cars: each car found, to leave out what is not a car and give names; " +
        "plates: the possible plates of one car, to check what is blurred; shot: twelve stills of one finished, blurred shot, to look for plates that were missed.")]
    public async Task<IEnumerable<ContentBlock>> LookAtPassingCars(Guid videoId, View view, [Description("Needed for plates and shot")] int? carId = null, CancellationToken ct = default)
    {
        var video = await MineAsync(videoId);
        var (_, shots) = await ProjectAsync(videoId, change: false);
        var store = await stores.OfAsync(video, ct);
        async Task<byte[]> Read(string name)
        {
            await using var data = await store.OpenAsync($"{video.Folder}cars/{name}", 0, null, ct) ?? throw new McpException("That picture is not there. Wait for the current step, or do the step again.");
            using var memory = new MemoryStream();
            await data.CopyToAsync(memory, ct);
            return memory.ToArray();
        }
        static ContentBlock Text(string text) => new TextContentBlock { Text = text };
        static ContentBlock Image(byte[] jpeg) => ImageContentBlock.FromBytes(jpeg, "image/jpeg");

        if (view == View.road) return [Text("A frame of the recording. Orange is where things moved."), Image(await Read("road.jpg"))];

        var blocks = new List<ContentBlock>();
        if (view == View.cars)
        {
            if (shots.Count == 0) throw new McpException("No cars were found yet.");
            foreach (var part in shots.Chunk(12))
            {
                blocks.Add(Text("Three to a row, row by row: " + string.Join(", ", part.Select(s => $"car {s.Id} at {Pages.Show.Length(s.Peak)}"))));
                blocks.Add(Image(await SheetAsync(await Task.WhenAll(part.Select(s => Read($"shot-{s.Id}.jpg"))), ".jpg", "tile=3x4", ct)));
            }
            return blocks;
        }

        var shot = shots.Find(s => s.Id == carId) ?? throw new McpException("Give the id of a car from get_passing_cars.");
        if (!shot.Made) throw new McpException("The shot of this car is not made yet.");
        if (view == View.shot)
            return [Text($"Stills of the shot of car {shot.Id}, in order, three to a row. Look for plates that can still be read."),
                Image(await SheetAsync([await Read($"clip-{shot.Id}.mp4")], ".mp4", "fps=3.6,scale=640:-2,tile=3x4", ct))];

        if (shot.Tracks.Count == 0) return [Text("Nothing that looks like a plate was found in this shot. Look at the shot itself.")];
        foreach (var part in shot.Tracks.Chunk(16))
        {
            blocks.Add(Text("Four to a row, row by row; the thing meant is in the yellow box: " + string.Join(", ", part.Select(t => $"{t.Number} ({Guess(t)})"))));
            blocks.Add(Image(await SheetAsync(await Task.WhenAll(part.Select(t => Read($"plate-{shot.Id}-{t.Number}.jpg"))), ".jpg", "tile=4x4", ct)));
        }
        return blocks;
    }

    [McpServerTool(Name = "scan_for_movement", Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Step 1 of making shots of passing cars: measures movement in the whole recording. The camera must have stood still. A long recording takes several minutes." + Ongoing)]
    public async Task<CarsInfo> ScanForMovement(Guid videoId)
    {
        LibraryTools.RequireChange(Http);
        var video = await MineAsync(videoId);
        await StartAsync(video, new EditJob { Kind = EditKind.Scan });
        return await GetPassingCars(videoId);
    }

    [McpServerTool(Name = "find_passing_cars", Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Step 2: finds the cars on the road. Look at the road first and choose a box around it, in percent of the picture, that leaves out people and trees. What is left out stays as it is. " +
        "Finding again keeps names and choices." + Ongoing)]
    public async Task<CarsInfo> FindPassingCars(Guid videoId, double? left = null, double? top = null, double? right = null, double? bottom = null,
        [Description("A car crosses at least this much of the picture, 5 to 100; higher when people are found as cars, lower when cars are missed")] int? travel = null,
        [Description("Furthest a car moves in a fifth of a second, 5 to 100; higher for fast cars close by")] int? jump = null)
    {
        LibraryTools.RequireChange(Http);
        var video = await MineAsync(videoId);
        var (project, _) = await ProjectAsync(videoId, change: true);
        var now = RoadOf(project);
        await LibraryTools.Try(async () =>
        {
            CarSteps.SetRoad(project, left ?? now.Left, top ?? now.Top, right ?? now.Right, bottom ?? now.Bottom, travel ?? (int)Math.Round(now.Travel), jump ?? (int)Math.Round(now.Jump));
            return await db.SaveChangesAsync();
        });
        await StartAsync(video, new EditJob { Kind = EditKind.Find });
        return await GetPassingCars(videoId);
    }

    [McpServerTool(Name = "choose_passing_cars", Destructive = true, Idempotent = true, OpenWorld = false), Description("Step 3: leaves out finds that are not cars, and names cars. Cars and values left out stay as they are.")]
    public async Task<CarsInfo> ChoosePassingCars(Guid videoId, CarChoice[] cars)
    {
        LibraryTools.RequireChange(Http);
        await MineAsync(videoId);
        var (project, shots) = await ProjectAsync(videoId, change: true);
        foreach (var choice in cars)
        {
            var shot = shots.Find(s => s.Id == choice.CarId) ?? throw new McpException($"There is no car {choice.CarId}. Nothing was changed.");
            CarSteps.ChooseCar(shot, choice.Use ?? !shot.Out, choice.Name ?? shot.Car);
        }
        project.SaveShots(shots);
        await db.SaveChangesAsync();
        return await GetPassingCars(videoId);
    }

    [McpServerTool(Name = "make_car_shots", Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Step 4: makes a 3.4-second shot that follows each chosen car, and blurs number plates. It takes one to two minutes for each car." + Ongoing)]
    public async Task<CarsInfo> MakeCarShots(Guid videoId)
    {
        LibraryTools.RequireChange(Http);
        var video = await MineAsync(videoId);
        var (_, shots) = await ProjectAsync(videoId, change: true);
        if (shots.TrueForAll(s => s.Out)) throw new McpException("No cars are chosen.");
        if (shots.TrueForAll(s => s.Out || s.Made)) throw new McpException("Every shot is already made.");
        await StartAsync(video, new EditJob { Kind = EditKind.Make });
        return await GetPassingCars(videoId);
    }

    [McpServerTool(Name = "choose_plates", Destructive = true, Idempotent = true, OpenWorld = false), Description(
        "Step 5: says which possible plates to blur, for all cars in one call, and blurs those shots again where needed. Look at the plates of every car first. Number plates must be blurred; " +
        "event number cards, wheels, windows and the like should not be." + Ongoing)]
    public async Task<CarsInfo> ChoosePlates(Guid videoId, PlateChoice[] plates)
    {
        LibraryTools.RequireChange(Http);
        var video = await MineAsync(videoId);
        var (project, shots) = await ProjectAsync(videoId, change: true);
        foreach (var choice in plates)
        {
            var shot = shots.Find(s => s.Id == choice.CarId && s.Made);
            var track = shot?.Tracks.Find(t => t.Number == choice.Plate) ?? throw new McpException($"There is no plate {choice.Plate} of car {choice.CarId}. Nothing was changed.");
            CarSteps.ChoosePlate(shot!, track, choice.Blur);
        }
        project.SaveShots(shots);
        await db.SaveChangesAsync();
        if (shots.Exists(s => !s.Out && s.Made && Editor.Changed(s))) await StartAsync(video, new EditJob { Kind = EditKind.Blur });
        return await GetPassingCars(videoId);
    }

    [McpServerTool(Name = "add_car_shots_to_library", Destructive = false, Idempotent = false, OpenWorld = false), Description(
        "Step 6: adds the finished shots to the user's library as new, private videos. Check the plates and shots first. Doing it twice adds them twice." + Ongoing)]
    public async Task<CarsInfo> AddCarShotsToLibrary(Guid videoId, [Description("True for one video with all cars, false for one for each car")] bool together = false,
        [Description("Ids of the user's other recordings whose finished shots go into the same videos; shots of a car with the same name are joined")] Guid[]? alsoFrom = null)
    {
        LibraryTools.RequireChange(Http);
        var video = await MineAsync(videoId);
        var (_, shots) = await ProjectAsync(videoId, change: true);
        if (shots.TrueForAll(s => s.Out) || shots.Exists(s => !s.Out && (!s.Made || Editor.Changed(s)))) throw new McpException("Some shots are not finished yet.");
        var others = (await Editor.OthersAsync(db, video)).ConvertAll(v => v.Id);
        if (alsoFrom?.Except(others).ToList() is { Count: > 0 } wrong) throw new McpException($"Recording {wrong[0]} has no finished shots.");
        await StartAsync(video, new EditJob { Kind = EditKind.Export, Together = together, Also = [.. alsoFrom ?? []] });
        return await GetPassingCars(videoId);
    }

    [McpServerTool(Name = "stop_video_step", Destructive = true, Idempotent = true, OpenWorld = false), Description("Stops the waiting or running clip, 360 video or step of passing cars on this video. The progress of that step is lost.")]
    public async Task<string> StopVideoStep(Guid videoId)
    {
        LibraryTools.RequireChange(Http);
        await MineAsync(videoId);
        return await Editor.CancelAsync(db, videoId) > 0 ? "Stopped." : throw new McpException("Nothing is running on this video.");
    }

    // ---------------------------------------------------------------- helpers

    private async Task<Video> MineAsync(Guid id)
    {
        var me = Access.UserId(Http.User);
        var video = await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.OwnerId == me && !v.IsPreview) ?? throw new McpException("No video of yours has that id.");
        return video.Status == VideoStatus.Ready ? video : throw new McpException("This video is not ready yet.");
    }

    private async Task<(CarProject Project, List<CarShot> Shots)> ProjectAsync(Guid video, bool change)
    {
        // While a step runs it owns the list of cars; a change made here would be lost.
        if (change && await Editor.OpenJobAsync(db, video) is { Status: RestoreStatus.Queued or RestoreStatus.Running }) throw new McpException(CarSteps.Wait);
        var project = await db.Cars.FirstOrDefaultAsync(p => p.VideoId == video) ?? throw new McpException("Use scan_for_movement first.");
        return (project, project.ReadShots());
    }

    private Task StartAsync(Video video, EditJob job) => LibraryTools.Try(async () => { await editor.AddAsync(db, credits, video, job); return true; });

    private static RoadInfo RoadOf(CarProject p)
    {
        static double Percent(int value, int of) => Math.Round(100.0 * value / of, 1);
        return new(Percent(p.Left, p.Columns), Percent(p.Top, p.Rows), Percent(p.Right, p.Columns), Percent(p.Bottom, p.Rows), Percent(p.MinTravel, p.Columns), Percent(p.MaxJump, p.Columns));
    }

    private static string Guess(PlateTrack track) => track.Late ? "perhaps still visible after blurring" : track.Card ? "looks like a card" : "looks like a plate";

    private CarsInfo Describe(Video video, CarProject? project, List<CarShot> shots, EditJob? job)
    {
        var used = shots.Where(s => !s.Out).ToList();
        var next = job?.Status is RestoreStatus.Queued or RestoreStatus.Running ? "Wait for the running step."
            : project is null ? "scan_for_movement"
            : shots.Count == 0 ? "look_at_passing_cars with view road, then find_passing_cars"
            : used.Count == 0 ? "No cars are chosen: find_passing_cars with another road, or choose_passing_cars"
            : used.Exists(s => !s.Made) ? "look_at_passing_cars with view cars, choose_passing_cars, then make_car_shots"
            : used.Exists(Editor.Changed) ? "choose_plates, to blur the changed shots again"
            : "look_at_passing_cars with view plates and view shot for each car, choose_plates where the guess is wrong, then add_car_shots_to_library";
        return new CarsInfo(video.Id, video.Title, job is null ? null : CarSteps.Name(job.Kind), job?.Status.ToString(), job?.Percent ?? 0, job?.Stage is "" ? null : job?.Stage, job is null ? null : TimeLeft.Of(job), job?.Error,
            project is null ? null : RoadOf(project),
            [.. shots.Select(s => new CarInfo(s.Id, Pages.Show.Length(s.Peak), s.Car is "" ? null : s.Car, !s.Out, s.Made, [.. s.Tracks.Select(t => new PlateInfo(t.Number, Guess(t), t.Blur, Editor.Wanted(s, t)))]))],
            next, $"{address.For(Http.Request)}/cars/{video.Id}");
    }

    /// <summary>Puts pictures, or stills of one shot, on one sheet.</summary>
    private async Task<byte[]> SheetAsync(byte[][] files, string ending, string filter, CancellationToken ct)
    {
        var folder = Path.Combine(config["WorkFolder"] ?? Path.Combine(Path.GetTempPath(), "simplz-upscale"), "pictures-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            for (var i = 0; i < files.Length; i++) await File.WriteAllBytesAsync(Path.Combine(folder, $"part{i:00}{ending}"), files[i], ct);
            string[] input = ending == ".jpg" ? ["-f", "image2", "-i", Path.Combine(folder, "part%02d.jpg")] : ["-i", Path.Combine(folder, "part00" + ending)];
            var sheet = Path.Combine(folder, "sheet.jpg");
            await Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", .. input, "-vf", filter, "-frames:v", "1", "-q:v", "3", sheet], ct);
            return await File.ReadAllBytesAsync(sheet, ct);
        }
        catch (InvalidOperationException) { throw new McpException("The pictures could not be made."); }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
