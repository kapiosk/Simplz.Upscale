namespace Simplz.Upscale.Web.Pages;

public sealed record PlayerModel(string Ticket, bool Download, string? Watermark, bool Is360 = false)
{
    // The browser's own full screen would show the video without the name, so the page offers its own.
    public string? HiddenControls => (Download ? "" : "nodownload noremoteplayback") + (string.IsNullOrEmpty(Watermark) ? "" : " nofullscreen");
}

public static class Show
{
    public static string Length(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{(int)t.TotalMinutes}:{t:ss}";
    }

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{(bytes == 0 ? 0 : Math.Max(1, bytes >> 20))} MB";
}
