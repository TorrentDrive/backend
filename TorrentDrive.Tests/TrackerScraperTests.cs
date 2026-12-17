using System.Net;
using System.Net.Sockets;
using TorrentDrive.Application.Services.Torrent;
using static TorrentDrive.Tests.TestSupport;

namespace TorrentDrive.Tests;

public class TrackerScraperTests
{
    private static readonly byte[] Hash = new byte[20];

    private static UdpTrackerScraper Scraper() => new(new NoHttp(), Validator());

    [Theory]
    [InlineData("http://tracker.example.com\\..\\announce")]
    [InlineData("http://tracker.example.com/a\\..\\announce")]
    [InlineData("http://tracker.example.com/%5c..%5c/announce")]
    [InlineData("http://tracker.example.com/a/../announce")]
    [InlineData("http://tracker.example.com/%2e%2e/announce")]
    [InlineData("http://127.0.0.1:6379/announce")]
    [InlineData("http://10.0.0.1/announce")]
    [InlineData("http://169.254.169.254/announce")]
    [InlineData("http://[::1]/announce")]
    [InlineData("http://redis:6379/announce")]
    [InlineData("ftp://tracker.example.com/announce")]
    [InlineData("http:///announce")]
    public void Refuses_unsafe_announce_urls(string url) =>
        Assert.Null(Scraper().BuildHttpScrapeUrl(url, Hash));

    [Fact]
    public void Builds_the_scrape_url_and_keeps_the_passkey() =>
        Assert.StartsWith("https://tracker.example.com/abc123/scrape?passkey=xY..z&info_hash=%00",
            Scraper().BuildHttpScrapeUrl("https://tracker.example.com/abc123/announce?passkey=xY..z", Hash));

    [Fact]
    public async Task Udp_scrape_sends_nothing_to_an_internal_tracker()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;

        var result = await Scraper().GetScrapeResultsAsync(new string('a', 40), [$"udp://127.0.0.1:{port}/announce"]);

        Assert.Equal(0, result.TrackersSuccess);
        Assert.Equal(0, server.Available);
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No HTTP expected");
    }
}
