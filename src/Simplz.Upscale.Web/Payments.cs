using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;

namespace Simplz.Upscale.Web;

/// <summary>
/// Sells extra minutes and storage through Stripe's own payment page, so card details never reach this app. It asks
/// Stripe how a payment went instead of waiting for a call from Stripe, so it also works behind a home router.
/// </summary>
public sealed class Payments(AppDb db, Credits credits, IHttpClientFactory http, IConfiguration config, ILogger<Payments> log)
{
    // These all have cents; Stripe counts some others, such as yen, differently.
    private static readonly string[] Currencies = ["eur", "usd", "gbp", "chf", "cad", "aud", "nzd", "sek", "nok", "dkk", "pln", "czk", "ron", "bgn"];

    public bool IsReady => !string.IsNullOrEmpty(config["Stripe:SecretKey"]);
    public bool IsTest => config["Stripe:SecretKey"]?.Contains("_test_") == true;
    public string Currency { get; } = Known(config["Stripe:Currency"]);

    private static string Known(string? currency) => string.IsNullOrEmpty(currency) ? "eur" : Array.Find(Currencies, c => c == currency.ToLowerInvariant())
        ?? throw new InvalidOperationException($"STRIPE_CURRENCY must be one of: {string.Join(", ", Currencies)}");

    public static string Price(int cents, string currency) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{cents / 100m:0.00} {currency.ToUpperInvariant()}");
    public static string Describe(OfferKind kind, int amount) => kind == OfferKind.Minutes ? $"{amount} extra processing minutes" : $"{amount} GB extra storage";

    /// <summary>Prepares a payment and returns the address of Stripe's page for it.</summary>
    public async Task<string> BeginAsync(AppUser user, Offer offer, string site, CancellationToken ct)
    {
        var purchase = new Purchase
        {
            Id = Guid.NewGuid(), UserId = user.Id, Kind = offer.Kind, Amount = offer.Amount, PriceCents = offer.PriceCents, Currency = Currency, Created = DateTimeOffset.UtcNow
        };
        var monthly = offer.Kind == OfferKind.Storage;
        var fields = new Dictionary<string, string>
        {
            ["mode"] = monthly ? "subscription" : "payment",
            ["line_items[0][quantity]"] = "1",
            ["line_items[0][price_data][currency]"] = Currency,
            ["line_items[0][price_data][unit_amount]"] = offer.PriceCents.ToString(),
            ["line_items[0][price_data][product_data][name]"] = Describe(offer.Kind, offer.Amount),
            ["customer_email"] = user.Email!,
            ["client_reference_id"] = purchase.Id.ToString("N"),
            ["success_url"] = $"{site}/account/plan?paid={purchase.Id:N}",
            ["cancel_url"] = $"{site}/account/plan"
        };
        if (monthly) fields["line_items[0][price_data][recurring][interval]"] = "month";
        var session = await CallAsync(HttpMethod.Post, "checkout/sessions", fields, ct) ?? throw new HttpRequestException("Stripe did not answer as expected.");
        purchase.SessionId = session.GetProperty("id").GetString()!;
        db.Purchases.Add(purchase);
        await db.SaveChangesAsync(ct);
        return session.GetProperty("url").GetString()!;
    }

    /// <summary>Asks Stripe about a purchase and applies the answer. When Stripe cannot be reached, everything stays as it is.</summary>
    public async Task RefreshAsync(Purchase purchase, CancellationToken ct)
    {
        try
        {
            if (purchase.Status == PurchaseStatus.Pending) await RefreshPaymentAsync(purchase, ct);
            else if (purchase.Status is PurchaseStatus.Active or PurchaseStatus.Unpaid) await RefreshSubscriptionAsync(purchase, ct);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Could not check purchase {Id}: {Message}", purchase.Id, e.Message);
        }
    }

    private async Task RefreshPaymentAsync(Purchase purchase, CancellationToken ct)
    {
        var session = await CallAsync(HttpMethod.Get, $"checkout/sessions/{purchase.SessionId}", null, ct);
        var status = session?.GetProperty("status").GetString();
        // Bank payments can take days to arrive, so a completed page is not yet a paid one.
        var paid = status == "complete" && session?.GetProperty("payment_status").GetString() is "paid" or "no_payment_required";
        if (!paid)
        {
            if (status is null or "expired" || purchase.Created < DateTimeOffset.UtcNow.AddDays(-14))
                await MoveAsync(purchase, PurchaseStatus.Pending, PurchaseStatus.Abandoned, ct);
            return;
        }

        await using var change = await db.Database.BeginTransactionAsync(ct);
        if (purchase.Kind == OfferKind.Storage) purchase.SubscriptionId = session?.GetProperty("subscription").GetString();
        // Only one caller can move it on from "pending", so nothing is ever given twice.
        if (await MoveAsync(purchase, PurchaseStatus.Pending, purchase.Kind == OfferKind.Minutes ? PurchaseStatus.Paid : PurchaseStatus.Active, ct) && purchase.Kind == OfferKind.Minutes)
        {
            credits.Give(purchase.UserId, purchase.Amount, "Bought");
            await db.SaveChangesAsync(ct);
        }
        await change.CommitAsync(ct);
    }

    private async Task RefreshSubscriptionAsync(Purchase purchase, CancellationToken ct) =>
        await ApplyAsync(purchase, await CallAsync(HttpMethod.Get, $"subscriptions/{purchase.SubscriptionId}", null, ct), ct);

    private async Task ApplyAsync(Purchase purchase, JsonElement? subscription, CancellationToken ct)
    {
        purchase.Ends = subscription is { } s && s.TryGetProperty("cancel_at", out var at) && at.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(at.GetInt64()) : null;
        await MoveAsync(purchase, purchase.Status, subscription?.GetProperty("status").GetString() switch
        {
            "active" or "trialing" or "past_due" => PurchaseStatus.Active, // Stripe tries a failed card again for a while
            null or "canceled" or "incomplete_expired" => PurchaseStatus.Ended,
            _ => PurchaseStatus.Unpaid
        }, ct);
    }

    /// <summary>Stops a monthly purchase at the end of the time already paid for.</summary>
    public async Task CancelAsync(Purchase purchase, CancellationToken ct) => await ApplyAsync(purchase,
        await CallAsync(HttpMethod.Post, $"subscriptions/{purchase.SubscriptionId}", new() { ["cancel_at_period_end"] = "true" }, ct), ct);

    private async Task<bool> MoveAsync(Purchase purchase, PurchaseStatus from, PurchaseStatus to, CancellationToken ct)
    {
        var (subscription, ends) = (purchase.SubscriptionId, purchase.Ends);
        var moved = await db.Purchases.Where(p => p.Id == purchase.Id && p.Status == from)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, to).SetProperty(p => p.SubscriptionId, subscription).SetProperty(p => p.Ends, ends), ct) == 1;
        if (moved) purchase.Status = to;
        return moved;
    }

    /// <summary>Returns nothing when Stripe does not know the item, for example after changing from test to real keys.</summary>
    private async Task<JsonElement?> CallAsync(HttpMethod method, string path, Dictionary<string, string>? fields, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{config["Stripe:Api"] ?? "https://api.stripe.com"}/v1/{path}");
        request.Headers.Authorization = new("Bearer", config["Stripe:SecretKey"]);
        request.Headers.Add("Stripe-Version", "2024-06-20");
        if (fields is not null) request.Content = new FormUrlEncodedContent(fields);
        using var response = await http.CreateClient("stripe").SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.IsSuccessStatusCode) return JsonDocument.Parse(text).RootElement;
        log.LogWarning("Stripe answered {Status}: {Text}", (int)response.StatusCode, text);
        throw new HttpRequestException($"Stripe answered {(int)response.StatusCode}.");
    }
}

/// <summary>Follows open payments every minute and monthly ones every hour.</summary>
public sealed class PaymentWatcher(IServiceScopeFactory scopes, ILogger<PaymentWatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        for (var minute = 0; await timer.WaitForNextTickAsync(ct); minute++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var payments = scope.ServiceProvider.GetRequiredService<Payments>();
                if (!payments.IsReady) continue;
                var hourly = minute % 60 == 0;
                foreach (var purchase in await scope.ServiceProvider.GetRequiredService<AppDb>().Purchases.AsNoTracking()
                    .Where(p => p.Status == PurchaseStatus.Pending || (hourly && (p.Status == PurchaseStatus.Active || p.Status == PurchaseStatus.Unpaid))).ToListAsync(ct))
                    await payments.RefreshAsync(purchase, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Checking payments failed; trying again in a minute"); }
        }
    }
}
