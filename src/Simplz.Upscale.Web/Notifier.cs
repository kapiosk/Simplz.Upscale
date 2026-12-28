using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web;

/// <summary>Tells people when a whole video is finished or failed: by email, or on their phone with the free ntfy app.</summary>
public sealed class Notifier(IServiceScopeFactory scopes, IConfiguration config, ILogger<Notifier> log) : BackgroundService
{
    private readonly bool _allowPrivate = config.GetValue<bool>("AllowPrivateStorage");
    private readonly HttpClient _web = PublicHttp.Create(config.GetValue<bool>("AllowPrivateStorage"), TimeSpan.FromSeconds(20));

    public bool CanEmail => !string.IsNullOrEmpty(config["Smtp:Host"]) && !string.IsNullOrEmpty(config["Smtp:From"]);

    /// <summary>A topic is an address such as https://ntfy.sh/some-long-random-name.</summary>
    public bool IsTopic(string text) => text.Length <= 300 && Uri.TryCreate(text, UriKind.Absolute, out var url) && url.UserInfo == "" && url.Query == "" && url.Fragment == "" &&
        (url.Scheme == "https" || (_allowPrivate && url.Scheme == "http")) && url.Segments.Length == 2 && url.Segments[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await RunOnceAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Notifications stopped; trying again"); }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        // A result counts as finished once it can be watched.
        var jobs = await db.Jobs.AsNoTracking().Include(j => j.Video!.Owner).Include(j => j.Result)
            .Where(j => !j.Notified && j.PreviewAt == null && (j.Status == RestoreStatus.Failed ||
                (j.Status == RestoreStatus.Done && (j.Result == null || j.Result.Status == VideoStatus.Ready || j.Result.Status == VideoStatus.Failed)))).ToListAsync(ct);
        foreach (var job in jobs)
        {
            // Marked first: after a crash, a lost message is better than the same one again and again.
            await db.Jobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Notified, true), ct);
            var good = job.Status == RestoreStatus.Done && job.Result?.Status == VideoStatus.Ready;
            if (job.Status == RestoreStatus.Done && job.Result is null) continue; // deleted meanwhile
            var problem = await SendAsync(job.Video!.Owner!, good ? "Your video is ready" : "A video could not be restored",
                good ? $"“{job.Video.Title}” is restored and ready to watch." : $"“{job.Video.Title}” could not be restored. The Jobs page has the details.",
                good ? $"/video/{job.ResultId}" : "/jobs", ct);
            if (problem is not null) log.LogWarning("A notification was not sent: {Problem}", problem);
        }
    }

    /// <summary>Sends to every place the account chose. Returns what went wrong, if anything.</summary>
    public async Task<string?> SendAsync(AppUser user, string title, string text, string path, CancellationToken ct)
    {
        var problems = new List<string>();
        var link = user.SiteUrl + path;
        if (user.NotifyTopic is { } topic && IsTopic(topic))
        {
            try
            {
                var url = new Uri(topic);
                // As JSON to the server's root: headers cannot carry Greek.
                using var body = new StringContent(JsonSerializer.Serialize(new { topic = url.Segments[1], title, message = text, click = link }));
                using var response = await _web.PostAsync(new Uri(url, "/"), body, ct);
                if (!response.IsSuccessStatusCode) problems.Add($"The ntfy server answered {(int)response.StatusCode}.");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { problems.Add("The ntfy server could not be reached."); }
        }
        if (user.NotifyEmail && CanEmail)
        {
            try
            {
                using var smtp = new SmtpClient(config["Smtp:Host"], config.GetValue("Smtp:Port", 587)) { EnableSsl = config.GetValue("Smtp:Tls", true), Timeout = 20000 };
                if (config["Smtp:User"] is { Length: > 0 } name) smtp.Credentials = new NetworkCredential(name, config["Smtp:Password"]);
                using var mail = new MailMessage(config["Smtp:From"]!, user.Email!, title, $"{text}\n\n{link}\n");
                await smtp.SendMailAsync(mail, ct);
            }
            catch (Exception e) when (e is SmtpException or FormatException)
            {
                log.LogWarning(e, "Email was not sent");
                problems.Add("The email could not be sent.");
            }
        }
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }
}
