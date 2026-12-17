using Microsoft.Extensions.Configuration;
using TorrentDrive.Infrastructure.Security;

namespace TorrentDrive.Tests;

internal static class TestSupport
{
    public static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value))
            .Build();

    public static OutboundUrlValidator Validator(params (string Key, string? Value)[] values) =>
        new(Config(values));
}
