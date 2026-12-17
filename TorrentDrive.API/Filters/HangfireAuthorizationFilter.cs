using System.Net;
using Hangfire.Dashboard;

namespace TorrentDrive.API.Filters
{
    /// <summary>
    /// The dashboard can delete and requeue jobs and has no login of its own, so it answers
    /// only requests made directly from the machine (in Docker, the container) it runs on.
    /// </summary>
    public class HangfireAuthorizationFilter : IDashboardAuthorizationFilter
    {
        // The frontend proxy and local reverse proxies connect over loopback on behalf of
        // remote users. These headers give them away.
        private static readonly string[] ProxyHeaders =
            ["Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Real-IP", "X-Original-For"];

        public bool Authorize(DashboardContext context) => IsDirectLocalRequest(context.GetHttpContext());

        public static bool IsDirectLocalRequest(HttpContext context) =>
            context.Connection.RemoteIpAddress is { } remote &&
            IPAddress.IsLoopback(remote) &&
            !ProxyHeaders.Any(context.Request.Headers.ContainsKey);
    }
}
