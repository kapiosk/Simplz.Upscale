using System.Net;
using System.Net.Mail;

namespace Simplz.Upscale.Web;

/// <summary>Sends plain-text email through Brevo when it has a key, otherwise through an SMTP server.</summary>
public sealed class Mailer(IConfiguration config, IHttpClientFactory web, ILogger<Mailer> log)
{
    private readonly string? _key = config["Brevo:ApiKey"]?.Trim();
    private readonly MailAddress? _from = MailAddress.TryCreate(config["Email:From"], out var from) ? from : null;

    public bool CanSend => _from is not null && (!string.IsNullOrEmpty(_key) || !string.IsNullOrEmpty(config["Smtp:Host"]));

    /// <summary>Returns why it was not sent, in words for whoever runs the site, or null when it was.</summary>
    public async Task<string?> SendAsync(string to, string subject, string text, CancellationToken ct)
    {
        if (!CanSend) return "Email is not set up.";
        string problem;
        try
        {
            if (string.IsNullOrEmpty(_key)) { await SmtpAsync(to, subject, text, ct); return null; }
            using var request = new HttpRequestMessage(HttpMethod.Post, (config["Brevo:Api"] ?? "https://api.brevo.com") + "/v3/smtp/email");
            request.Headers.TryAddWithoutValidation("api-key", _key);
            var sender = _from!.DisplayName == "" ? "Simplz.Upscale" : _from.DisplayName;
            request.Content = JsonContent.Create(new { sender = new { name = sender, email = _from.Address }, to = new[] { new { email = to } }, subject, textContent = text });
            await request.Content.LoadIntoBufferAsync(ct); // sent with its length, not in chunks
            using var response = await web.CreateClient("brevo").SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return null;
            var answer = await response.Content.ReadAsStringAsync(ct);
            problem = $"Brevo answered {(int)response.StatusCode}: {answer[..Math.Min(answer.Length, 300)]}";
        }
        catch (Exception e) when (e is SmtpException or FormatException or HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { problem = e.Message; }
        log.LogWarning("Email was not sent: {Problem}", problem);
        return problem;
    }

    private async Task SmtpAsync(string to, string subject, string text, CancellationToken ct)
    {
        using var smtp = new SmtpClient(config["Smtp:Host"], config.GetValue("Smtp:Port", 587)) { EnableSsl = config.GetValue("Smtp:Tls", true), Timeout = 20000 };
        if (config["Smtp:User"] is { Length: > 0 } name) smtp.Credentials = new NetworkCredential(name, config["Smtp:Password"]);
        using var mail = new MailMessage(_from!, new MailAddress(to)) { Subject = subject, Body = text };
        await smtp.SendMailAsync(mail, ct);
    }
}
