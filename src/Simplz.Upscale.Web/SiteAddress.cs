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

    /// <summary>True for a visitor who came to the public address without its encryption.</summary>
    public bool ShouldBeHttps(HttpRequest request) =>
        _public?.Scheme == "https" && !request.IsHttps && string.Equals(request.Host.Host, _public.Host, StringComparison.OrdinalIgnoreCase);
}
