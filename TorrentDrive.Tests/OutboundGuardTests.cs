using System.Net;
using System.Net.Sockets;
using Amazon.S3.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TorrentDrive.Application.Validators;
using TorrentDrive.Core.Entities.Jobs;
using TorrentDrive.Core.Enums;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;
using TorrentDrive.Core.Options;
using TorrentDrive.Infrastructure.Extensions;
using TorrentDrive.Infrastructure.Security;
using TorrentDrive.Infrastructure.Services.Health;
using static TorrentDrive.Tests.TestSupport;

namespace TorrentDrive.Tests;

public class OutboundGuardTests
{
    [Theory]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://10.0.1.1")]
    [InlineData("https://172.17.0.1")]
    [InlineData("https://192.168.1.10:9000")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://100.64.0.1")]
    [InlineData("https://0.0.0.0")]
    [InlineData("https://224.0.0.1")]
    [InlineData("https://127.1")]
    [InlineData("https://2130706433")]
    [InlineData("https://[::1]")]
    [InlineData("https://[::]")]
    [InlineData("https://[::ffff:127.0.0.1]")]
    [InlineData("https://[fe80::1]")]
    [InlineData("https://[fd00::1]")]
    [InlineData("https://[64:ff9b::a9fe:a9fe]")]
    [InlineData("https://localhost")]
    [InlineData("https://postgres:5432")]
    [InlineData("https://api.")]
    [InlineData("http://postgres:5432")]
    [InlineData("http://redis:6379/INFO%0d%0a")]
    [InlineData("https://s3.example.com/INFO%0d%0a")]
    [InlineData("https://s3.example.com/INFO\r\n")]
    [InlineData("http://s3.example.com")]
    [InlineData("https://user:pass@s3.example.com")]
    [InlineData("https://s3.example.com?x=1")]
    [InlineData("https://s3.example.com#x")]
    [InlineData("https://s3.example.com/a/../b")]
    [InlineData("https://s3.example.com/%2e%2e/b")]
    [InlineData("https://s3.example.com\\..\\b")]
    [InlineData("ftp://s3.example.com")]
    [InlineData("s3.example.com")]
    public void Blocks_unsafe_s3_endpoints(string endpoint) =>
        Assert.Throws<ValidationException>(() => Validator().ValidateS3Endpoint(endpoint));

    [Theory]
    [InlineData("https://s3.amazonaws.com")]
    [InlineData("https://s3.us-west-004.backblazeb2.com")]
    [InlineData("https://abc123.r2.cloudflarestorage.com/")]
    [InlineData("https://storage.example.com:9000/minio")]
    [InlineData("https://8.8.8.8")]
    public void Allows_public_https_endpoints(string endpoint) =>
        Validator().ValidateS3Endpoint(endpoint);

    [Theory]
    [InlineData("minio")]
    [InlineData("other, minio")]
    public void Allows_listed_internal_hosts_when_http_is_opted_in(string allowed) =>
        Validator(("Security:AllowedInternalHosts", allowed), ("Security:AllowInsecureS3Http", "true"))
            .ValidateS3Endpoint("http://minio:9000");

    [Fact]
    public void Allow_list_does_not_enable_http_on_its_own() =>
        Assert.Throws<ValidationException>(() =>
            Validator(("Security:AllowedInternalHosts:0", "192.168.1.100"))
                .ValidateS3Endpoint("http://192.168.1.100:9000"));

    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    public async Task Refuses_a_public_name_that_resolves_to_an_internal_address(string resolved)
    {
        var validator = new OutboundUrlValidator(Config(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse(resolved) }));

        await Assert.ThrowsAsync<HttpRequestException>(() => validator.ResolveAsync("rebind.example.com"));
    }

    [Fact]
    public async Task Listed_host_may_resolve_to_a_private_address()
    {
        var validator = new OutboundUrlValidator(Config(("Security:AllowedInternalHosts", "minio.lan.example.com")),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.168.1.100") }));

        Assert.Single(await validator.ResolveAsync("minio.lan.example.com"));
    }

    [Fact]
    public async Task SafeExternal_client_refuses_loopback_and_never_reaches_the_listener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var services = new ServiceCollection();
        services.AddOutboundGuard(Config());
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(SecurityOptions.SafeExternalClient);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://127.0.0.1:{port}/"));
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task SafeExternal_client_does_not_follow_redirects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = RespondOnce(listener, "HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        using var client = new HttpClient(Validator(("Security:AllowedInternalHosts", "127.0.0.1")).CreateHandler());
        var response = await client.GetAsync($"http://127.0.0.1:{port}/");

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        await server;
    }

    [Fact]
    public async Task S3_client_checks_the_address_when_it_connects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // The name passes the static check and only turns out to be internal on resolve.
        var validator = new OutboundUrlValidator(Config(),
            (_, _) => Task.FromResult(new[] { IPAddress.Loopback }));
        using var client = GuardedS3Client.Create(validator, $"https://rebind.example.com:{port}", "key", "secret", "bucket", TimeSpan.FromSeconds(5), 0);

        await Assert.ThrowsAnyAsync<Exception>(() => client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "bucket" }));
        Assert.False(listener.Pending());
    }

    [Theory]
    [InlineData("https://127.0.0.1:1", "NotConfigured", "internal address")]
    [InlineData("https://rebind.example.com", "Unreachable", "Could not connect to the configured S3 endpoint.")]
    public async Task Health_probe_reports_no_network_detail(string endpoint, string reason, string message)
    {
        var validator = new OutboundUrlValidator(Config(),
            (_, _) => Task.FromResult(new[] { IPAddress.Loopback }));
        var probe = new S3HealthProbe(validator, NullLogger<S3HealthProbe>.Instance);
        var profile = new UserStorageProfile
        {
            ProviderType = StorageProviderType.S3,
            CredentialsJson = $$"""{"endpoint":"{{endpoint}}","accessKey":"a","secretKey":"b","bucketName":"bucket"}"""
        };

        var result = await probe.ProbeAsync(profile);

        Assert.Equal(reason, result.Reason);
        Assert.Contains(message, result.Message);
        Assert.DoesNotContain("Blocked outbound", result.Message);
    }

    [Theory]
    [InlineData("my-bucket")]
    [InlineData("my.bucket.01")]
    public void Allows_valid_bucket_names(string name) => StorageProfileValidator.ValidateS3BucketName(name);

    [Theory]
    [InlineData("bucket/path")]
    [InlineData("bucket\\path")]
    [InlineData("a..b")]
    [InlineData("../etc")]
    [InlineData("Bucket")]
    [InlineData("ab")]
    [InlineData("bucket\n")]
    [InlineData("bucket?x=1")]
    public void Rejects_unsafe_bucket_names(string name) =>
        Assert.Throws<ValidationException>(() => StorageProfileValidator.ValidateS3BucketName(name));

    [Fact]
    public void Stored_profile_with_a_path_in_its_bucket_name_cannot_connect() =>
        Assert.Throws<ValidationException>(() =>
            GuardedS3Client.Create(Validator(), "https://s3.example.com", "a", "b", "bucket/path"));

    private static async Task RespondOnce(TcpListener listener, string response)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        var stream = connection.GetStream();
        _ = await stream.ReadAsync(new byte[4096]);
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response));
    }
}
