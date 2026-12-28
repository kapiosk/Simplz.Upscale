using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Media;

namespace Simplz.Upscale.Web;

/// <summary>Protects the first sign-up, so a stranger cannot claim a freshly installed app.</summary>
public sealed class SetupCode(IServiceScopeFactory scopes, IConfiguration config, ILogger<SetupCode> log)
{
    public string Value { get; } = config["SetupCode"] is { Length: > 0 } code ? code : Access.RandomToken();

    public async Task AnnounceAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await scope.ServiceProvider.GetRequiredService<AppDb>().Users.AnyAsync())
            log.LogWarning("No accounts yet. Create the first one at /account/register with setup code {Code}", Value);
    }
}
