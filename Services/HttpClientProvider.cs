using System.Net;
using System.Net.Sockets;

namespace tinypod.Services;

/// <summary>Creates the HTTP clients used to talk to podcast hosts.</summary>
public static class HttpClientProvider
{
    /// <summary>
    /// User agent sent with every request.
    ///
    /// Podcast hosts — and the WAFs in front of them — refuse agents that do not look
    /// like a browser, so a plain browser signature is used. Do not append the project
    /// URL to it: hosts that block agent strings mentioning a repository outright
    /// answer with 403, and no amount of retrying gets past that.
    /// </summary>
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>The address of the proxy of the user when nothing else was chosen.</summary>
    public const string DefaultProxyHost = "127.0.0.1";

    /// <summary>The port of the proxy of the user when nothing else was chosen.</summary>
    public const int DefaultProxyPort = 7890;

    /// <summary>How the app reaches the internet.</summary>
    public static ProxyMode ProxyMode { get; set; } = ProxyMode.None;

    /// <summary>The address of the proxy of the user.</summary>
    public static string ProxyHost { get; set; } = DefaultProxyHost;

    /// <summary>The port of the proxy of the user.</summary>
    public static int ProxyPort { get; set; } = DefaultProxyPort;

    /// <summary>
    /// Builds a client. The <paramref name="accept"/> header says what the caller
    /// expects; the default is the one a feed or an image answers with.
    ///
    /// The client goes through the proxy that is configured now — the proxy is asked
    /// for every request, so a change of the setting takes effect right away, even
    /// though the clients themselves are built once, when the app starts.
    /// </summary>
    public static HttpClient Create(TimeSpan timeout, string? accept = null)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = ConnectAsync,
            Proxy = new ConfiguredProxy(),
        };

        var client = new HttpClient(handler) { Timeout = timeout };

        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd(
            accept ?? "application/rss+xml, application/atom+xml, application/xml, text/xml, image/*, */*");
        return client;
    }

    /// <summary>
    /// The proxy that is configured now.
    ///
    /// The handler asks this for every request, so the proxy can be changed while the
    /// app runs: the clients are built once, when the app starts, and the setting is
    /// read again for every request that goes out.
    /// </summary>
    private sealed class ConfiguredProxy : IWebProxy
    {
        public ICredentials? Credentials { get; set; }

        /// <summary>
        /// The proxy for the given address — or the address itself, which means that
        /// the request goes out directly.
        /// </summary>
        public Uri GetProxy(Uri destination)
        {
            // A service on this machine — a local Ollama, for instance — is reached
            // directly: sending it through a proxy usually fails, and there is
            // nothing the proxy could do with a loopback address.
            if (destination.IsLoopback)
            {
                return destination;
            }

            switch (ProxyMode)
            {
                case ProxyMode.System:
                    // The proxy of the system. It answers with the address itself
                    // when the system has no proxy for it, and then the request goes
                    // out directly.
                    return HttpClient.DefaultProxy.GetProxy(destination) ?? destination;

                case ProxyMode.Custom:
                    return new Uri($"http://{ProxyHost}:{ProxyPort}");

                default:
                    // No proxy: the address itself means a direct connection.
                    return destination;
            }
        }

        /// <summary>True when the request goes out directly.</summary>
        public bool IsBypassed(Uri host) => ProxyMode == ProxyMode.None || host.IsLoopback;
    }

    /// <summary>
    /// Connects to a host, trying each resolved address in turn.
    ///
    /// <see cref="HttpClient"/> normally walks the DNS results in order, which means a host
    /// that advertises an AAAA record without a working IPv6 route makes every request
    /// stall until the connect timeout expires. Trying IPv4 first avoids that, and the
    /// per-attempt timeout keeps a single unreachable address from blocking the rest.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
        }
        catch (Exception ex)
        {
            throw new HttpRequestException($"Could not resolve '{endpoint.Host}'.", ex);
        }

        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"Could not resolve '{endpoint.Host}'.");
        }

        var ordered = addresses
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();

        Exception? lastError = null;

        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };

            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(TimeSpan.FromSeconds(8));

                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), attempt.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                lastError = ex;
                socket.Dispose();
            }
        }

        throw new HttpRequestException($"Could not connect to '{endpoint.Host}'.", lastError);
    }
}
