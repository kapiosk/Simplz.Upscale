using Microsoft.AspNetCore.Mvc;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Mcp;
using Simplz.Upscale.Web.Media;
using Simplz.Upscale.Web.Restore;
using Simplz.Upscale.Web.Storage;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddDbContext<AppDb>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Database")));
services.AddDataProtection().PersistKeysToDbContext<AppDb>().SetApplicationName("Simplz.Upscale");

var storage = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
services.AddSingleton<IObjectStore>(_ => storage.Provider.ToLowerInvariant() switch
{
    "s3" => new S3Store(storage),
    "azure" => new AzureStore(storage),
    _ => throw new InvalidOperationException($"Storage:Provider must be S3 or Azure, not '{storage.Provider}'")
});

services.AddIdentityCore<AppUser>(o =>
    {
        o.Password.RequiredLength = 10;
        o.Password.RequireDigit = o.Password.RequireLowercase = o.Password.RequireUppercase = o.Password.RequireNonAlphanumeric = false;
        o.User.RequireUniqueEmail = true;
        o.Lockout.MaxFailedAccessAttempts = 8;
    })
    .AddEntityFrameworkStores<AppDb>().AddClaimsPrincipalFactory<AdminClaim>().AddSignInManager().AddDefaultTokenProviders();
services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/account/login";
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
});
// Notice a password reset within a minute, so other devices are signed out.
services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));
services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TokenAuth>(TokenAuth.SchemeName, null);
services.AddAuthorization(o => o.AddPolicy(TokenAuth.SchemeName, p => p.AddAuthenticationSchemes(TokenAuth.SchemeName).RequireAuthenticatedUser()));
services.AddHttpContextAccessor();
services.AddMcpServer(o =>
{
    o.ServerInfo = new() { Name = "simplz-upscale", Title = "Simplz.Upscale", Version = "1.0" };
    o.ServerInstructions = "The user's private home-video library. Videos often show family and children: create public links only when the user asks, and prefer short, view-only ones. " +
        "To cut, join, layer or reframe videos, use create_project, look at a draft, then make the final video; cut_clip is quicker for one piece. " +
        "To make shots of cars that drive past, start with get_passing_cars; it says what to do next. Never share a shot in which a number plate can be read.";
}).WithHttpTransport(o => o.Stateless = true).WithTools<LibraryTools>().WithTools<CarTools>().WithTools<ProjectTools>();

services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/");
    o.Conventions.AllowAnonymousToPage("/Share");
    o.Conventions.AllowAnonymousToPage("/Error");
    foreach (var page in (string[])["Login", "Register", "Reset", "Code"]) o.Conventions.AllowAnonymousToPage($"/Account/{page}");
});
services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
services.Configure<CookieTempDataProviderOptions>(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
services.AddRouting(o => o.LowercaseUrls = true);
services.AddScoped<Access>();
services.AddScoped<Library>();
services.AddScoped<Credits>();
services.AddScoped<Simplz.Upscale.Web.Timelines.Projects>();
services.AddScoped<Payments>();
services.AddHttpClient("brevo", c => c.Timeout = TimeSpan.FromSeconds(20));
services.AddHttpClient("stripe", c => c.Timeout = TimeSpan.FromSeconds(20));
services.AddSingleton<Stores>();
services.AddSingleton<SetupCode>();
services.AddSingleton<SiteAddress>();
services.AddSingleton<Processor>();
services.AddSingleton<Pictures>();
services.AddSingleton<Editor>();
services.AddSingleton<WorkerState>();
services.AddSingleton<Mailer>();
services.AddSingleton<Notifier>();
services.AddSingleton<Backup>();
services.AddHostedService(s => s.GetRequiredService<Processor>());
services.AddHostedService(s => s.GetRequiredService<Editor>());
services.AddHostedService(s => s.GetRequiredService<Notifier>());
services.AddHostedService(s => s.GetRequiredService<Backup>());
services.AddHostedService<PaymentWatcher>();

var formPosts = builder.Configuration.GetValue("FormPostsPerMinute", 10);
// Slows down password guessing: a limited number of form posts a minute from one address on the public pages.
services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        HttpMethods.IsPost(http.Request.Method) && (http.Request.Path.StartsWithSegments("/s") || http.Request.Path.StartsWithSegments("/account"))
            ? RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = formPosts, Window = TimeSpan.FromMinutes(1) })
            : RateLimitPartition.GetNoLimiter(""));
});

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<AppDb>().Database.MigrateAsync();
await app.Services.GetRequiredService<IObjectStore>().PrepareAsync(CancellationToken.None);
if (args is ["import", ..]) return await Import.RunAsync(app.Services, args[1..]);
if (args is ["restore-videos"]) return await Backup.RestoreAsync(app.Services);
if (args is ["reset-link", var email]) return await ResetLink.PrintAsync(app.Services, email);
await app.Services.GetRequiredService<SetupCode>().AnnounceAsync();

// Only trust forwarded addresses when told that a proxy is in front.
if (app.Configuration.GetValue<bool>("BehindProxy"))
{
    var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost };
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}

var address = app.Services.GetRequiredService<SiteAddress>();
app.Use((http, next) =>
{
    if (!address.ShouldBeHttps(http.Request)) return next(http);
    http.Response.Redirect($"https://{http.Request.Host}" + http.Request.PathBase + http.Request.Path + http.Request.QueryString, permanent: false, preserveMethod: true);
    return Task.CompletedTask;
});

// Browsers apply form-action to where a form leads as well, so buying needs Stripe's page in it.
var forms = string.IsNullOrEmpty(app.Configuration["Stripe:SecretKey"]) ? "'self'" : "'self' https://checkout.stripe.com";
app.UseExceptionHandler("/error");
app.Use((http, next) =>
{
    var headers = http.Response.Headers;
    headers.ContentSecurityPolicy = $"default-src 'self'; media-src 'self' blob:; worker-src 'self' blob:; img-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action {forms}";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer"; // share addresses are secret
    headers["X-Robots-Tag"] = "noindex, nofollow";
    return next(http);
});
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapUploads();
app.MapPlayback();
app.MapCars();
app.MapWorker();
app.MapMcp("/mcp").RequireAuthorization(TokenAuth.SchemeName);
app.MapGet("/health", () => "ok");
app.Run();
return 0;
