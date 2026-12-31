using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Cars;

/// <summary>The choices a person makes between the steps. The page and Claude's tools both use these.</summary>
public static class CarSteps
{
    public const string Wait = "Wait until the current step is finished.";

    public static string Name(EditKind kind) => kind switch
    {
        EditKind.Mark360 => "Mark as 360 video",
        EditKind.Join360 => "Join into a 360 video",
        EditKind.Clip => "Cut a clip",
        EditKind.Project => "Make the video of a project",
        EditKind.Scan => "Passing cars: look for movement",
        EditKind.Find => "Passing cars: find the cars",
        EditKind.Make => "Passing cars: make the shots",
        EditKind.Blur => "Passing cars: blur plates",
        _ => "Passing cars: add to the library"
    };

    /// <summary>Everything is in percent of the picture.</summary>
    public static void SetRoad(CarProject project, double left, double top, double right, double bottom, int travel, int jump)
    {
        static int Block(double percent, int of) => (int)Math.Round(Math.Clamp(percent, 0, 100) / 100 * of);
        var (t, b, l, r) = (Block(top, project.Rows), Block(bottom, project.Rows), Block(left, project.Columns), Block(right, project.Columns));
        if (b - t < 2 || r - l < 10) throw new Library.RuleException("The road is too small. Draw a larger box.");
        if (travel is < 5 or > 100 || jump is < 5 or > 100) throw new Library.RuleException("One of the settings is outside its range.");
        (project.Top, project.Bottom, project.Left, project.Right) = (t, b, l, r);
        (project.MinTravel, project.MaxJump) = (Block(travel, project.Columns), Block(jump, project.Columns));
    }

    public static void ChooseCar(CarShot shot, bool use, string name)
    {
        name = name.Trim();
        (shot.Out, shot.Car) = (!use, name[..Math.Min(name.Length, 80)]);
    }

    public static void ChoosePlate(CarShot shot, PlateTrack track, bool blur)
    {
        shot.Fixes.RemoveAll(f => f.IsFor(track));
        // Only what differs from the app's own guess, or from what the shot shows now, has to be remembered.
        if (blur != (!track.Card && !track.Late) || blur != track.Blur) shot.Fixes.Add(new PlateFix(track.Middle, track.Box.X, track.Box.Y, blur));
    }
}
