namespace Simplz.Upscale.Web;

/// <summary>The address in links that are given to others: PublicUrl when set, otherwise the one the visitor used.</summary>
public sealed class SiteAddress
{
    private readonly Uri? _public;
    private readonly bool _overCloudflare;

    public SiteAddress(IConfiguration settings)
    {
        _overCloudflare = settings.GetValue("VideoOverCloudflare", true);
        if (settings["PublicUrl"] is not { Length: > 0 } text) return;
        if (!Uri.TryCreate(text, UriKind.Absolute, out _public) || _public.Scheme is not ("http" or "https") || _public.PathAndQuery != "/")
            throw new InvalidOperationException($"PUBLIC_URL must look like https://videos.example.com, not '{text}'");
    }

    public string For(HttpRequest request) => _public?.GetLeftPart(UriPartial.Authority) ?? $"{request.Scheme}://{request.Host}";

    /// <summary>False when videos may not be played through Cloudflare (downloads still may) and this visitor comes that way. Cloudflare adds Cf-Ray itself, so visitors cannot leave it out.</summary>
    public bool CanStream(HttpRequest request) => _overCloudflare || !request.Headers.ContainsKey("Cf-Ray");

    /// <summary>The same page at the public address, for a visitor who came through Cloudflare and cannot play videos there.</summary>
    public string? PlayAt(HttpRequest request) => CanStream(request) || _public is null || IsPublic(request) ? null : For(request) + request.Path;

    private bool IsPublic(HttpRequest request) => string.Equals(request.Host.Host, _public?.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a visitor who came to the public address, or through Cloudflare, without encryption.</summary>
    public bool ShouldBeHttps(HttpRequest request) =>
        _public?.Scheme == "https" && !request.IsHttps && (IsPublic(request) || request.Headers.ContainsKey("Cf-Ray"));
}
