using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web;

/// <summary>How long running work still needs, from the time it took so far. Says nothing until that is a fair guess.</summary>
public static class TimeLeft
{
    public static string? Of(EditJob job) => job.Status == RestoreStatus.Running ? Text(job.Percent, job.Seconds) : null;

    /// <summary>
    /// A worker that has been silent for a while is off or away, so nobody knows when it ends. Once it has finished a
    /// piece it says itself how long the rest takes, which is the better guess, so there is no second one then.
    /// </summary>
    public static string? Of(RestoreJob job) => job.Status == RestoreStatus.Running && !job.Stage.EndsWith(" left") && job.LastSeen > DateTimeOffset.UtcNow.AddMinutes(-2) ? Text(job.Percent, job.Seconds) : null;

    public static string? Text(int percent, double seconds)
    {
        if (percent is < 3 or >= 100 || seconds < 5) return null;
        var minutes = seconds * (100 - percent) / percent / 60;
        if (minutes < 1) return "less than a minute left";
        if (minutes < 59.5) return $"about {Math.Round(minutes)} min left";
        // Nobody needs the exact minute of something that takes hours.
        var rounded = (int)Math.Round(minutes / 5) * 5;
        return $"about {rounded / 60} h{(rounded % 60 == 0 ? "" : $" {rounded % 60} min")} left";
    }
}
