using System.Net;
using System.Net.Sockets;
using Amazon.Runtime;

namespace Simplz.Upscale.Web.Storage;

/// <summary>
/// Connects only to public internet addresses. Accounts type in their own storage and notification addresses, and without this they
/// could make the server call the database, the router or a cloud's metadata service. The check is on the address
/// actually connected to, so a name that changes its answer does not get around it.
/// </summary>
public sealed class PublicHttp : HttpClientFactory
{
    private static readonly IPNetwork[] Private =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24",
            "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3"
        }.Select(IPNetwork.Parse)
    ];
    private static readonly IPNetwork PublicV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] TunnelsV6 = [IPNetwork.Parse("2001::/23"), IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("2002::/16")];

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? !Private.Any(n => n.Contains(address))
            : PublicV6.Contains(address) && !TunnelsV6.Any(n => n.Contains(address));
    }

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => Create(allowPrivate: false, TimeSpan.FromMinutes(10));

    public static HttpClient Create(bool allowPrivate, TimeSpan timeout) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectCallback = allowPrivate ? null : ConnectAsync
    }) { Timeout = timeout };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct)).Where(IsPublic).ToArray();
        if (addresses.Length == 0) throw new HttpRequestException("Only public internet addresses can be used.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
