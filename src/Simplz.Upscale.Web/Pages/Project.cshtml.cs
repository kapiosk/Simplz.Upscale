using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Timelines;

namespace Simplz.Upscale.Web.Pages;

/// <summary>The editor. Everything is an ordinary form; project.js draws a timeline and a preview on top of it.</summary>
public sealed class ProjectModel(Projects projects, Access access, Credits credits, SiteAddress address) : PageModel
{
    public Project Project { get; private set; } = null!;
    public Timeline Timeline { get; private set; } = null!;
    public Dictionary<Guid, Video> Sources { get; private set; } = [];
    public List<Video> Library { get; private set; } = [];
    public EditJob? Job { get; private set; }
    public Credits.Balance Balance { get; private set; } = null!;
    public double Minutes { get; private set; }
    public double DraftMinutes { get; private set; }
    public double HighMinutes { get; private set; }
    public string? Error { get; private set; }
    public double At { get; private set; }
    public int Selected { get; private set; }
    public bool CanStream => address.CanStream(Request);
    public string? PlayAt => address.PlayAt(Request);
    [TempData] public string? Message { get; set; }

    private string Me => Access.UserId(User);
    public string TicketFor(Guid video) => access.UserTicket(HttpContext, video);
    public static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await projects.FindAsync(id, Me) is not { } project) return NotFound();
        await ShowAsync(project, Timeline.Read(project.Data));
        return Page();
    }

    /// <summary>How far the video is, for the page to refresh that part.</summary>
    public async Task<IActionResult> OnGetStateAsync(Guid id)
    {
        if (await projects.FindAsync(id, Me) is not { } project) return NotFound();
        Response.Headers.CacheControl = "no-store";
        Job = await projects.JobAsync(project.Id);
        return Partial("_ProjectJob", Job);
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid id)
    {
        if (await projects.FindAsync(id, Me) is not { } project) return NotFound();
        try { await projects.RemoveAsync(project); }
        catch (Library.RuleException e) { Message = e.Message; return RedirectToPage(new { id }); }
        return Redirect("/projects");
    }

    public async Task<IActionResult> OnPostStopAsync(Guid id)
    {
        if (await projects.FindAsync(id, Me) is null) return NotFound();
        await projects.StopAsync(id);
        return RedirectToPage(new { id });
    }

    /// <summary>Saves the form and then does what the button says, such as split:3.</summary>
    public async Task<IActionResult> OnPostAsync(Guid id, int version, string? title, string? at, Guid? item, string? place, [FromForm(Name = "do")] string? action)
    {
        if (await projects.FindAsync(id, Me) is not { } project) return NotFound();
        var (what, target) = (action ?? "save").Split(':') is [var a, var b] ? (a, b) : (action ?? "save", "");
        _ = int.TryParse(target, out var number);
        var timeline = Timeline.Read(project.Data);
        At = Times.TryRead(at, out var moment) ? moment : 0;
        try
        {
            if (what == "undo") project = await projects.UndoAsync(project);
            else
            {
                ReadForm(timeline);
                Selected = number;
                var before = timeline.Parts.Select(p => p.Id).Concat(timeline.Layers.Select(l => l.Id)).ToHashSet();
                switch (what)
                {
                    case "split": Projects.Split(timeline, number, At); break;
                    case "up": Projects.Move(timeline, number, -1); break;
                    case "down": Projects.Move(timeline, number, 1); break;
                    case "remove": Projects.Remove(timeline, number); Selected = 0; break;
                    case "text": Projects.AddText(timeline, At); break;
                    case "black": Projects.AddBlack(timeline); break;
                    case "add":
                        var video = (await projects.LibraryAsync(Me)).Find(v => v.Id == item) ?? throw new Library.RuleException("Choose something from your library first.");
                        if (place == "over") Projects.AddOver(timeline, video, At); else Projects.Add(timeline, video, At);
                        break;
                }
                if (what is "text" or "black" or "add") Selected = timeline.Parts.Select(p => p.Id).Concat(timeline.Layers.Select(l => l.Id)).First(i => !before.Contains(i));
                project = await projects.SaveAsync(project, version, title, timeline);
            }
            if (what == "make") await projects.MakeAsync(project, Enum.TryParse<Quality>(target, out var quality) ? quality : Quality.Standard);
            timeline = Timeline.Read(project.Data);
        }
        catch (Library.RuleException e) { Error = e.Message; }

        if (Request.Headers.ContainsKey("X-Save"))
        {
            // Typing goes on while this is saved, so the page keeps its own fields.
            return new JsonResult(new { version = project.Version, error = Error, costs = Error is null ? await CostsAsync(timeline) : null });
        }
        if (Request.Headers.ContainsKey("X-Part"))
        {
            await ShowAsync(project, timeline);
            return Partial("_Project", this);
        }
        if (Error is null) return RedirectToPage(new { id });
        await ShowAsync(project, timeline);
        return Page();
    }

    private async Task ShowAsync(Project project, Timeline timeline)
    {
        ModelState.Clear();
        (Project, Timeline) = (project, timeline);
        Sources = await projects.SourcesAsync(timeline, Me);
        Library = await projects.LibraryAsync(Me);
        Job = await projects.JobAsync(project.Id);
        Balance = await credits.BalanceAsync(Me);
        await CostsAsync(timeline);
    }

    private async Task<string[]> CostsAsync(Timeline timeline)
    {
        (DraftMinutes, Minutes, HighMinutes) = (await projects.EstimateAsync(Projects.Work(timeline, Quality.Draft)), await projects.EstimateAsync(Projects.Work(timeline, Quality.Standard)), await projects.EstimateAsync(Projects.Work(timeline, Quality.High)));
        return [About(DraftMinutes), About(Minutes), About(HighMinutes)];
    }

    public static string About(double minutes) => minutes < 1.5 ? "about 1 minute" : $"about {Math.Round(minutes):0} minutes";

    /// <summary>Reads the fields of every piece and layer. The hidden fields part and layer give their order.</summary>
    private void ReadForm(Timeline timeline)
    {
        var form = Request.Form;
        if (!form.ContainsKey("items")) return;
        string? Text(string name, int id) => form[$"{name}-{id}"].FirstOrDefault();
        static Library.RuleException Wrong(string what) => new($"“{what}” is not a number this page can read. Write times like 1:23.5.");
        double Time(string name, int id, double now) => Text(name, id) is not { } t ? now : Times.TryRead(t, out var s) ? s : throw Wrong(t);
        double Real(string name, int id, double now) => Text(name, id) is not { } t ? now : double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : throw Wrong(t);
        int Whole(string name, int id, int now) => (int)Math.Clamp(Math.Round(Real(name, id, now)), -1e6, 1e6);
        List<T> InOrder<T>(string name, List<T> list, Func<T, int> of)
        {
            var order = form[name].Select(v => int.TryParse(v, out var n) ? n : 0).ToList();
            return [.. list.Where(x => order.Contains(of(x))).OrderBy(x => order.IndexOf(of(x)))];
        }

        if (Enum.TryParse<Shape>(form["shape"], out var shape)) timeline.Shape = shape;
        if (int.TryParse(form["lensAngle"], out var angle)) timeline.LensAngle = angle;
        timeline.Parts = InOrder("part", timeline.Parts, p => p.Id);
        timeline.Layers = InOrder("layer", timeline.Layers, l => l.Id);
        foreach (var p in timeline.Parts)
        {
            (p.From, p.To, p.Fade) = (Time("from", p.Id, p.From), Time("to", p.Id, p.To), Real("fade", p.Id, p.Fade));
            (p.Speed, p.Volume, p.Fill) = (Real("speed", p.Id, p.Speed), Whole("volume", p.Id, p.Volume), form[$"fill-{p.Id}"].Contains("true"));
            (p.Yaw, p.Pitch, p.Field) = (Whole("yaw", p.Id, p.Yaw), Whole("pitch", p.Id, p.Pitch), Whole("field", p.Id, p.Field));
        }
        if (timeline.Parts.Count > 0) timeline.Parts[0].Fade = 0;
        foreach (var l in timeline.Layers)
        {
            (l.At, l.Length, l.From) = (Time("at", l.Id, l.At), Time("length", l.Id, l.Length), Time("from", l.Id, l.From));
            (l.Text, l.Colour) = ((Text("text", l.Id) ?? l.Text).ReplaceLineEndings("\n"), Text("colour", l.Id) ?? l.Colour);
            (l.X, l.Y, l.Size) = (Whole("x", l.Id, l.X), Whole("y", l.Id, l.Y), Whole("size", l.Id, l.Size));
            (l.Opacity, l.Volume) = (Whole("opacity", l.Id, l.Opacity), Whole("volume", l.Id, l.Volume));
            (l.FadeIn, l.FadeOut) = (Real("fadeIn", l.Id, l.FadeIn), Real("fadeOut", l.Id, l.FadeOut));
        }
    }
}
