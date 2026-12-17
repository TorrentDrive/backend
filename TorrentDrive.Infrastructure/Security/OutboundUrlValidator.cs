using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;
using TorrentDrive.Core.Options;

namespace TorrentDrive.Infrastructure.Security
{
    public sealed class OutboundUrlValidator : IOutboundUrlValidator
    {
        private static readonly IPNetwork[] Blocked = new[]
        {
            // IPv4: unspecified, private, CGNAT, loopback, link-local/metadata,
            // IETF protocol assignments, multicast, reserved and broadcast.
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
            "172.16.0.0/12", "192.0.0.0/24", "192.168.0.0/16", "224.0.0.0/4", "240.0.0.0/4",
            // IPv6: unspecified/loopback/IPv4-compatible, IPv4-mapped, local NAT64,
            // unique local, link-local, site-local, multicast.
            "::/96", "::ffff:0:0/96", "64:ff9b:1::/48", "fc00::/7", "fe80::/10", "fec0::/10", "ff00::/8"
        }.Select(IPNetwork.Parse).ToArray();

        // NAT64 and 6to4 carry an IPv4 address inside, which is judged on its own.
        private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");
        private static readonly IPNetwork SixToFour = IPNetwork.Parse("2002::/16");

        private readonly HashSet<string> _allowed;
        private readonly bool _allowInsecureS3Http;
        private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dns;
        private readonly Lazy<SocketsHttpHandler> _shared;

        public OutboundUrlValidator(
            IConfiguration configuration,
            Func<string, CancellationToken, Task<IPAddress[]>>? dns = null)
        {
            // Accepts "a,b" (environment variable) as well as a JSON array.
            var section = configuration.GetSection($"{SecurityOptions.SectionName}:{nameof(SecurityOptions.AllowedInternalHosts)}");
            _allowed = section.GetChildren().Select(c => c.Value).Append(section.Value)
                .SelectMany(v => (v ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Select(Normalize)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _allowInsecureS3Http = bool.TryParse(
                configuration[$"{SecurityOptions.SectionName}:{nameof(SecurityOptions.AllowInsecureS3Http)}"], out var http) && http;

            _dns = dns ?? Dns.GetHostAddressesAsync;
            _shared = new(CreateSocketsHandler);
        }

        public static bool IsBlockedAddress(IPAddress address)
        {
            if (Nat64.Contains(address))
                return IsBlockedAddress(new IPAddress(address.GetAddressBytes().AsSpan(12, 4)));
            if (SixToFour.Contains(address))
                return IsBlockedAddress(new IPAddress(address.GetAddressBytes().AsSpan(2, 4)));

            return Blocked.Any(network => network.Contains(address));
        }

        public bool IsHostPermitted(string host)
        {
            var name = Normalize(host);
            if (name.Length == 0) return false;
            if (_allowed.Contains(name)) return true;
            if (IPAddress.TryParse(name, out var ip)) return !IsBlockedAddress(ip);

            // A name without a dot only resolves on a local network (api, postgres, redis).
            return name.Contains('.');
        }

        public void ValidateS3Endpoint(string? endpoint)
        {
            const string code = "InvalidS3Endpoint";

            if (string.IsNullOrWhiteSpace(endpoint))
                throw new ValidationException(code, "S3 endpoint is required");

            // The raw text is inspected, encoded and decoded, because Uri silently
            // normalises away backslashes and dot segments.
            var decoded = Uri.UnescapeDataString(endpoint);

            if (decoded.Any(char.IsControl))
                throw new ValidationException(code, "S3 endpoint must not contain control characters");
            if (decoded.Contains('\\') || decoded.Split('/').Any(s => s is "." or ".."))
                throw new ValidationException(code, "S3 endpoint must not contain backslashes or dot segments");
            if (endpoint.Contains('?') || endpoint.Contains('#'))
                throw new ValidationException(code, "S3 endpoint must not contain a query string or fragment");

            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new ValidationException(code, "S3 endpoint must be an absolute https:// URL");

            if (uri.Scheme == Uri.UriSchemeHttp && !_allowInsecureS3Http)
                throw new ValidationException(code,
                    "S3 endpoint must use https. To allow http, set Security:AllowInsecureS3Http to true.");

            if (uri.UserInfo.Length > 0)
                throw new ValidationException(code, "S3 endpoint must not contain a user name or password");

            if (!IsHostPermitted(uri.DnsSafeHost))
                throw new ValidationException(code,
                    "S3 endpoint points to an internal address. To allow it, add the host to Security:AllowedInternalHosts.");
        }

        public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken = default)
        {
            var name = Normalize(host);

            if (!IsHostPermitted(name))
                throw new HttpRequestException($"Blocked outbound destination: {name}");

            var addresses = IPAddress.TryParse(name, out var literal)
                ? [literal]
                : await _dns(name, cancellationToken);

            if (addresses.Length == 0)
                throw new HttpRequestException($"Host did not resolve: {name}");

            // One blocked address refuses the whole host: a mixed answer is how rebinding
            // attacks look.
            if (!_allowed.Contains(name) &&
                addresses.Any(a => IsBlockedAddress(a) && !_allowed.Contains(a.ToString())))
                throw new HttpRequestException($"Blocked outbound destination: {name}");

            return addresses;
        }

        public HttpMessageHandler CreateHandler() => CreateSocketsHandler();

        public HttpMessageHandler SharedHandler => _shared.Value;

        private SocketsHttpHandler CreateSocketsHandler() => new()
        {
            AllowAutoRedirect = false,
            // Through a proxy the callback would only ever see the proxy's address.
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (context, cancellationToken) =>
            {
                // Resolved and checked here, immediately before the socket opens, so a
                // DNS answer that changed since validation cannot slip through.
                var addresses = await ResolveAsync(context.DnsEndPoint.Host, cancellationToken);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        private static string Normalize(string host) => host.Trim().Trim('[', ']').TrimEnd('.');
    }
}
