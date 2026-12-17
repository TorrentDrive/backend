using System.Net;
using Microsoft.AspNetCore.Http;
using TorrentDrive.API.Filters;

namespace TorrentDrive.Tests;

public class HangfireDashboardTests
{
    private static bool Allowed(string? remote, string? header = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remote == null ? null : IPAddress.Parse(remote);
        if (header != null) context.Request.Headers[header] = "x";
        return HangfireAuthorizationFilter.IsDirectLocalRequest(context);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Allows_a_direct_request_from_the_same_machine(string remote) => Assert.True(Allowed(remote));

    [Theory]
    [InlineData(null)]
    [InlineData("172.17.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("203.0.113.7")]
    public void Refuses_other_machines(string? remote) => Assert.False(Allowed(remote));

    [Theory]
    [InlineData("Forwarded")]
    [InlineData("X-Forwarded-For")]
    [InlineData("x-forwarded-host")]
    [InlineData("X-Forwarded-Proto")]
    [InlineData("X-Real-IP")]
    [InlineData("X-Original-For")]
    public void Refuses_a_request_relayed_by_a_local_proxy(string header) => Assert.False(Allowed("127.0.0.1", header));
}
