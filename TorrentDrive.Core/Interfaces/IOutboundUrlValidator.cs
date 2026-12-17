using System.Net;

namespace TorrentDrive.Core.Interfaces
{
    /// <summary>
    /// Decides which network destinations user-supplied URLs (S3 endpoints, trackers,
    /// torrent downloads) may reach. Internal addresses are refused unless the operator
    /// lists them in Security:AllowedInternalHosts.
    /// </summary>
    public interface IOutboundUrlValidator
    {
        /// <summary>Static check, no DNS: false for blocked IP literals and single-label names.</summary>
        bool IsHostPermitted(string host);

        /// <summary>Throws ValidationException when the S3 endpoint URI breaks policy. No DNS.</summary>
        void ValidateS3Endpoint(string? endpoint);

        /// <summary>
        /// Resolves a host and returns its addresses. Throws HttpRequestException when any
        /// of them is blocked. Connect to the returned addresses, never to the name again.
        /// </summary>
        Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken = default);

        /// <summary>A new handler that applies this policy at connect time and never follows redirects.</summary>
        HttpMessageHandler CreateHandler();

        /// <summary>One pooled handler for clients that are not built by IHttpClientFactory.</summary>
        HttpMessageHandler SharedHandler { get; }
    }
}
