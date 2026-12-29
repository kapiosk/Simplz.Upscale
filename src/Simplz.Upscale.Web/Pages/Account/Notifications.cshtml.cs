using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web.Pages.Account;

public sealed class NotificationsModel(SiteAddress address, AppDb db, Notifier notifier) : PageModel
{
    public AppUser Account { get; private set; } = null!;
    public bool CanEmail => notifier.CanEmail;
    public string Suggestion { get; } = "https://ntfy.sh/videos-" + Guid.NewGuid().ToString("N")[..20];
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync() => Account = (await db.Users.FindAsync(Access.UserId(User)))!;

    public async Task<IActionResult> OnPostAsync(string? topic, bool email, bool test, CancellationToken ct)
    {
        await OnGetAsync();
        topic = string.IsNullOrWhiteSpace(topic) ? null : topic.Trim();
        if (topic is not null && !notifier.IsTopic(topic))
        {
            Error = "That is not an ntfy address. It looks like https://ntfy.sh/your-topic";
            return Page();
        }
        (Account.NotifyTopic, Account.NotifyEmail, Account.SiteUrl) = (topic, email && CanEmail, address.For(Request));
        await db.SaveChangesAsync(ct);
        Message = "Saved.";
        if (test) Message = topic is null && !Account.NotifyEmail ? "Saved. Choose at least one way to be told before sending a test."
            : await notifier.SendAsync(Account, "Test from Simplz.Upscale", "Notifications work.", "/jobs", ct) is { } problem ? $"Saved, but the test failed. {problem}" : "Saved, and a test was sent.";
        return RedirectToPage();
    }
}
