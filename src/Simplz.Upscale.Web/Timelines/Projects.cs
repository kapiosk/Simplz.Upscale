using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using static Simplz.Upscale.Web.Library;

namespace Simplz.Upscale.Web.Timelines;

/// <summary>The rules for projects and clips. The pages and Claude's tools both use these.</summary>
public sealed partial class Projects(AppDb db, Credits credits, Editor editor)
{
    public const int MaxItems = 80, MaxSteps = 30;
    private const double Longest = 4 * 3600;

    public Task<Project?> FindAsync(Guid id, string owner) => db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.OwnerId == owner);

    /// <summary>Everything of this account that can go into a project.</summary>
    public Task<List<Video>> LibraryAsync(string owner) => db.Videos.AsNoTracking().Where(v => v.OwnerId == owner && !v.IsPreview && v.Status == VideoStatus.Ready).OrderBy(v => v.Title).ToListAsync();

    public async Task<Dictionary<Guid, Video>> SourcesAsync(Timeline timeline, string owner)
    {
        var used = timeline.Used.ToList();
        return await db.Videos.AsNoTracking().Where(v => used.Contains(v.Id) && v.OwnerId == owner && !v.IsPreview && v.Status == VideoStatus.Ready).ToDictionaryAsync(v => v.Id);
    }

    public async Task<Project> CreateAsync(string owner, string? title, Timeline timeline)
    {
        if (await db.Projects.CountAsync(p => p.OwnerId == owner) >= 200) throw new RuleException("You have 200 projects. Remove one first.");
        Number(timeline);
        Check(timeline, await SourcesAsync(timeline, owner));
        var project = new Project { Id = Guid.NewGuid(), OwnerId = owner, Title = TitleOf(title), Data = timeline.Write(), Version = 1, Created = DateTimeOffset.UtcNow, Changed = DateTimeOffset.UtcNow };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project;
    }

    /// <summary>Starts a project with these videos after each other, in the order they were filmed.</summary>
    public async Task<Project> CreateAsync(string owner, string? title, Guid[] videos)
    {
        var timeline = new Timeline();
        var chosen = (await LibraryAsync(owner)).Where(v => videos.Contains(v.Id)).OrderBy(v => v.Taken == null).ThenBy(v => v.Taken, StringComparer.Ordinal).ThenBy(v => v.Title, StringComparer.Ordinal).ToList();
        if (chosen.Count > 0 && chosen.TrueForAll(v => v.Is360 || Editor.IsLens(v))) timeline.Shape = Shape.Around;
        else if (chosen.Find(v => v.Kind != VideoKind.Sound) is { Width: > 0 } first) timeline.Shape = first.Height > first.Width * 1.2 ? Shape.Tall : first.Width < first.Height * 1.5 ? Shape.Classic : Shape.Wide;
        foreach (var video in chosen) Add(timeline, video, 0);
        return await CreateAsync(owner, string.IsNullOrWhiteSpace(title) ? chosen.Count == 1 ? chosen[0].Title : "New project" : title, timeline);
    }

    /// <summary>Saves a change. Version is the one the change was based on; a change made elsewhere meanwhile is never overwritten.</summary>
    public async Task<Project> SaveAsync(Project project, int version, string? title, Timeline timeline)
    {
        Number(timeline);
        Check(timeline, await SourcesAsync(timeline, project.OwnerId));
        var (data, name) = (timeline.Write(), TitleOf(title ?? project.Title));
        if (project.Version != version) throw new RuleException("This project was changed somewhere else meanwhile. Here is the newest version; your last change is not in it.");
        if (data == project.Data && name == project.Title) return project;
        var before = data == project.Data ? project.Before : [.. project.Before.TakeLast(MaxSteps - 1), project.Data];
        return await WriteAsync(project, version, name, data, before);
    }

    public async Task<Project> UndoAsync(Project project)
    {
        if (project.Before.Count == 0) throw new RuleException("There is nothing to undo.");
        return await WriteAsync(project, project.Version, project.Title, project.Before[^1], project.Before[..^1]);
    }

    private async Task<Project> WriteAsync(Project project, int version, string title, string data, List<string> before)
    {
        if (await db.Projects.Where(p => p.Id == project.Id && p.Version == version).ExecuteUpdateAsync(s => s.SetProperty(p => p.Title, title).SetProperty(p => p.Data, data)
            .SetProperty(p => p.Before, before).SetProperty(p => p.Version, version + 1).SetProperty(p => p.Changed, DateTimeOffset.UtcNow)) == 0)
            throw new RuleException("This project was changed somewhere else meanwhile. Your last change was not saved.");
        return (await FindAsync(project.Id, project.OwnerId))!;
    }

    public async Task RemoveAsync(Project project)
    {
        if (await JobAsync(project.Id) is { Status: RestoreStatus.Queued or RestoreStatus.Running }) throw new RuleException("Its video is being made. Stop that first.");
        await db.Projects.Where(p => p.Id == project.Id).ExecuteDeleteAsync();
    }

    /// <summary>The last time a video was made from this project.</summary>
    public Task<EditJob?> JobAsync(Guid project) => db.Edits.AsNoTracking().Where(e => e.ProjectId == project).OrderByDescending(e => e.Created).FirstOrDefaultAsync();

    public async Task<int> StopAsync(Guid project) => await db.Edits.Where(e => e.ProjectId == project && (e.Status == RestoreStatus.Queued || e.Status == RestoreStatus.Running))
        .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, RestoreStatus.Cancelled));

    public async Task MakeAsync(Project project, Quality quality)
    {
        var timeline = Timeline.Read(project.Data);
        var sources = await SourcesAsync(timeline, project.OwnerId);
        Check(timeline, sources);
        if (timeline.Parts.Select(p => p.VideoId).OfType<Guid>().Select(id => sources[id]).FirstOrDefault() is not { } main) throw new RuleException("Add a video or picture to the main row first.");
        await editor.AddAsync(db, credits, main, new EditJob { Kind = EditKind.Project, ProjectId = project.Id, Plan = timeline.Write(), Quality = quality, Work = Work(timeline, quality) });
    }

    /// <summary>Cuts a piece out of one video. A 360 video, or the two files of a 360 camera, stays 360 video unless flat is chosen.</summary>
    public async Task ClipAsync(Video video, double from, double to, Quality quality, bool flat, Shape shape, int yaw, int pitch, int field, int lensAngle)
    {
        if (video.Kind != VideoKind.Video) throw new RuleException("Only a video can be cut.");
        var around = video.Is360 || Editor.IsLens(video);
        if (Editor.IsLens(video) && await Editor.OtherLensAsync(db, video) is null) throw new RuleException("The file of the other lens is not in the library, or not ready yet.");
        if (!around) shape = Shape.Wide;
        else if (!flat) shape = Shape.Around;
        else if (shape == Shape.Around) shape = Shape.Wide;
        var timeline = new Timeline
        {
            Shape = shape, LensAngle = lensAngle,
            Parts = [new Part { Id = 1, VideoId = video.Id, From = from, To = Math.Min(to, video.Duration), Yaw = yaw, Pitch = around && !flat ? 0 : pitch, Field = field }]
        };
        Check(timeline, new() { [video.Id] = video });
        await editor.AddAsync(db, credits, video, new EditJob { Kind = EditKind.Clip, Plan = timeline.Write(), Quality = quality, Work = around ? Work(timeline, quality) : (to - from) * 30 * video.Width * video.Height / 1e6 });
    }

    // ---------------------------------------------------------------- what it will cost

    /// <summary>Millions of pixels to make, at 30 frames a second.</summary>
    public static double Work(Timeline timeline, Quality quality) => Timeline.SizeOf(timeline.Shape, quality) is var (w, h) ? timeline.Length * 30 * w * h / 1e6 : 0;

    /// <summary>Processing minutes this will take, going by the last ones made here.</summary>
    public async Task<double> EstimateAsync(double work)
    {
        var past = await db.Edits.AsNoTracking().Where(e => e.Status == RestoreStatus.Done && e.Work > 0).OrderByDescending(e => e.Created).Take(10).Select(e => new { e.Work, e.Seconds }).ToListAsync();
        var speed = past.Count > 0 ? past.Sum(e => e.Seconds) / past.Sum(e => e.Work) : 0.01;
        return Math.Max(0.1, Math.Ceiling(work * speed / 6) / 10);
    }

    // ---------------------------------------------------------------- changing a timeline

    public static void Add(Timeline timeline, Video video, double at)
    {
        if (video.Kind == VideoKind.Sound) timeline.Layers.Add(new Layer { Kind = LayerKind.Sound, VideoId = video.Id, At = at, Length = video.Duration, FadeOut = Math.Min(2, video.Duration / 4) });
        else timeline.Parts.Add(new Part { VideoId = video.Id, To = video.Duration, Volume = video.Kind == VideoKind.Picture ? 0 : 100 });
        Number(timeline);
    }

    /// <summary>Puts a video or picture over the main row, small in a corner.</summary>
    public static void AddOver(Timeline timeline, Video video, double at)
    {
        if (video.Kind == VideoKind.Sound) { Add(timeline, video, at); return; }
        timeline.Layers.Add(new Layer { Kind = video.Kind == VideoKind.Picture ? LayerKind.Picture : LayerKind.Video, VideoId = video.Id, At = at, Length = Math.Min(video.Duration, 10), X = 80, Y = 20, Volume = 0 });
        Number(timeline);
    }

    public static void AddText(Timeline timeline, double at)
    {
        timeline.Layers.Add(new Layer { Kind = LayerKind.Text, At = at, Text = "Your text", Y = 85, Size = 7, FadeIn = 0.5, FadeOut = 0.5 });
        Number(timeline);
    }

    public static void AddBlack(Timeline timeline)
    {
        timeline.Parts.Add(new Part { To = 4, Volume = 0 });
        Number(timeline);
    }

    /// <summary>Cuts a piece or a layer in two at a moment of the project.</summary>
    public static void Split(Timeline timeline, int id, double at)
    {
        if (timeline.Parts.FindIndex(p => p.Id == id) is >= 0 and var i)
        {
            var part = timeline.Parts[i];
            var middle = part.From + (at - timeline.Starts()[i]) * part.Speed;
            if (middle - part.From < 0.1 * part.Speed || part.To - middle < 0.1 * part.Speed) throw new RuleException("Choose a moment inside this piece to split it at.");
            var second = part.Copy();
            (second.Id, second.From, second.Fade, part.To) = (0, middle, 0, middle);
            timeline.Parts.Insert(i + 1, second);
            Settle(timeline);
        }
        else if (timeline.Layers.FindIndex(l => l.Id == id) is >= 0 and var j)
        {
            var layer = timeline.Layers[j];
            var first = at - layer.At;
            if (first < 0.1 || layer.Length - first < 0.1) throw new RuleException("Choose a moment inside this layer to split it at.");
            var second = layer.Copy();
            (second.Id, second.At, second.Length, second.FadeIn) = (0, at, layer.Length - first, 0);
            if (layer.Kind is LayerKind.Video or LayerKind.Sound) second.From += first;
            (layer.Length, layer.FadeOut) = (first, 0);
            timeline.Layers.Insert(j + 1, second);
        }
        Number(timeline);
    }

    public static void Move(Timeline timeline, int id, int by)
    {
        static void In<T>(List<T> list, int i, int by)
        {
            if (i < 0 || i + by < 0 || i + by >= list.Count) return;
            (list[i], list[i + by]) = (list[i + by], list[i]);
        }
        In(timeline.Parts, timeline.Parts.FindIndex(p => p.Id == id), by);
        Settle(timeline);
        In(timeline.Layers, timeline.Layers.FindIndex(l => l.Id == id), by);
    }

    public static void Remove(Timeline timeline, int id)
    {
        timeline.Parts.RemoveAll(p => p.Id == id);
        timeline.Layers.RemoveAll(l => l.Id == id);
        Settle(timeline);
    }

    /// <summary>Shortens fades that no longer fit between their pieces.</summary>
    private static void Settle(Timeline timeline)
    {
        for (var i = 1; i < timeline.Parts.Count; i++)
            timeline.Parts[i].Fade = Math.Min(timeline.Parts[i].Fade, Math.Floor(Math.Min(timeline.Parts[i].Length, timeline.Parts[i - 1].Length) * 50) / 100);
    }

    /// <summary>Gives everything a number of its own. Numbers that are there already stay.</summary>
    private static void Number(Timeline timeline)
    {
        var next = Math.Max(timeline.Parts.Select(p => p.Id).DefaultIfEmpty().Max(), timeline.Layers.Select(l => l.Id).DefaultIfEmpty().Max()) + 1;
        var seen = new HashSet<int>();
        foreach (var part in timeline.Parts) if (part.Id <= 0 || !seen.Add(part.Id)) seen.Add(part.Id = next++);
        foreach (var layer in timeline.Layers) if (layer.Id <= 0 || !seen.Add(layer.Id)) seen.Add(layer.Id = next++);
        if (timeline.Parts.Count > 0) timeline.Parts[0].Fade = 0;
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex Colour { get; }

    private static string TitleOf(string? title) => string.IsNullOrWhiteSpace(title) || title.Trim().Length > 150 ? throw new RuleException("Give the project a title of at most 150 characters.") : title.Trim();

    /// <summary>Says in plain words what is wrong with a timeline.</summary>
    public static void Check(Timeline timeline, Dictionary<Guid, Video> sources)
    {
        static void Range(double value, double from, double to, string what)
        {
            if (!(value >= from && value <= to)) throw new RuleException($"{what} must be between {from} and {to}.");
        }
        if (timeline.Parts.Count + timeline.Layers.Count > MaxItems) throw new RuleException($"A project can have {MaxItems} pieces and layers. Make a video of a part first, and use that.");
        if (!Enum.IsDefined(timeline.Shape)) throw new RuleException("That shape does not exist.");
        Range(timeline.LensAngle, 150, 220, "The degrees each lens sees");
        for (var i = 0; i < timeline.Parts.Count; i++)
        {
            var (part, name) = (timeline.Parts[i], $"Piece {i + 1}");
            var video = part.VideoId is { } id ? sources.GetValueOrDefault(id) ?? throw new RuleException($"{name}: its video is no longer in your library. Remove this piece.") : null;
            if (video?.Kind == VideoKind.Sound) throw new RuleException($"{name} is a sound. Add it as a layer.");
            Range(part.Speed, 0.25, 4, $"{name}: the speed");
            Range(part.Volume, 0, 200, $"{name}: the volume");
            Range(part.Yaw, -180, 180, $"{name}: the direction to look in");
            Range(part.Pitch, -90, 90, $"{name}: how far to look up");
            Range(part.Field, 30, 140, $"{name}: the width of the view");
            if (!(part.From >= 0 && part.To - part.From >= 0.1 * part.Speed)) throw new RuleException($"{name}: the end must come after the start.");
            if (video is { Kind: VideoKind.Video } && part.To > video.Duration + 0.5) throw new RuleException($"{name}: “{video.Title}” is only {Times.Write(video.Duration)} long.");
            if (video is not { Kind: VideoKind.Video } && part.To - part.From > 600) throw new RuleException($"{name}: a picture can stay for 10 minutes at most.");
            if (timeline.Shape == Shape.Around && video is not null && !video.Is360 && !Editor.IsLens(video)) throw new RuleException($"{name}: “{video.Title}” is not a 360 video, so it does not fit into one. Choose another shape.");
            if (!(part.Fade >= 0 && part.Fade <= 10)) throw new RuleException($"{name}: the fade must be between 0 and 10 seconds.");
            if (i > 0 && part.Fade > Math.Min(part.Length, timeline.Parts[i - 1].Length) / 2) throw new RuleException($"{name}: the fade is longer than half of the piece or of the one before it.");
        }
        foreach (var layer in timeline.Layers)
        {
            var name = layer.Kind switch { LayerKind.Text => "Text", LayerKind.Sound => "Sound", LayerKind.Picture => "Picture layer", _ => "Video layer" } + $" at {Times.Write(layer.At)}";
            if (!Enum.IsDefined(layer.Kind)) throw new RuleException("That kind of layer does not exist.");
            Range(layer.At, 0, Longest, $"{name}: the start");
            Range(layer.Length, 0.1, Longest, $"{name}: the length");
            Range(layer.X, 0, 100, $"{name}: the place");
            Range(layer.Y, 0, 100, $"{name}: the place");
            Range(layer.Size, 1, layer.Kind == LayerKind.Text ? 40 : 100, $"{name}: the size");
            Range(layer.Opacity, 0, 100, $"{name}: how solid it is");
            Range(layer.Volume, 0, 200, $"{name}: the volume");
            if (!(layer.FadeIn >= 0 && layer.FadeOut >= 0 && layer.FadeIn + layer.FadeOut <= layer.Length + 0.001)) throw new RuleException($"{name}: the fades are longer than the layer.");
            if (layer.Kind == LayerKind.Text)
            {
                if (string.IsNullOrWhiteSpace(layer.Text) || layer.Text.Length > 500) throw new RuleException($"{name}: write between 1 and 500 characters.");
                if (!Colour.IsMatch(layer.Colour)) throw new RuleException($"{name}: a colour looks like #ffcc00.");
                layer.VideoId = null;
                continue;
            }
            var video = sources.GetValueOrDefault(layer.VideoId ?? Guid.Empty) ?? throw new RuleException($"{name}: its file is no longer in your library. Remove this layer.");
            if (layer.Kind == LayerKind.Picture != (video.Kind == VideoKind.Picture) || (layer.Kind == LayerKind.Video && video.Kind != VideoKind.Video)) throw new RuleException($"{name}: “{video.Title}” is not of that kind.");
            if (layer.Kind != LayerKind.Picture && !(layer.From >= 0 && layer.From < video.Duration)) throw new RuleException($"{name}: “{video.Title}” is only {Times.Write(video.Duration)} long.");
            if (layer.Kind != LayerKind.Picture && layer.From + layer.Length > video.Duration + 0.5) layer.Length = Math.Max(0.1, video.Duration - layer.From);
            if (layer.FadeIn + layer.FadeOut > layer.Length) (layer.FadeIn, layer.FadeOut) = (Math.Min(layer.FadeIn, layer.Length / 2), Math.Min(layer.FadeOut, layer.Length / 2));
        }
        if (timeline.Length > Longest) throw new RuleException("A project can be 4 hours long at most.");
    }
}
