using Microsoft.AspNetCore.DataProtection;
using TorrentDrive.Infrastructure.Security;

namespace TorrentDrive.Tests;

public class CredentialEncryptionTests
{
    private const string Json = """{"secretKey":"s3cr3t"}""";

    [Fact]
    public void Json_column_round_trips_as_an_encrypted_json_string()
    {
        var converter = StoredSecret.Json(new EphemeralDataProtectionProvider());

        var stored = (string)converter.ConvertToProvider(Json)!;

        Assert.StartsWith("\"enc:v1:", stored);
        Assert.DoesNotContain("s3cr3t", stored);
        Assert.Equal(Json, converter.ConvertFromProvider(stored));
    }

    [Fact]
    public void Text_column_round_trips()
    {
        var converter = StoredSecret.Text(new EphemeralDataProtectionProvider());

        var stored = (string)converter.ConvertToProvider("GOCSPX-secret")!;

        Assert.StartsWith("enc:v1:", stored);
        Assert.Equal("GOCSPX-secret", converter.ConvertFromProvider(stored));
    }

    [Fact]
    public void Rows_written_before_encryption_are_read_unchanged()
    {
        var provider = new EphemeralDataProtectionProvider();

        Assert.Equal(Json, StoredSecret.Json(provider).ConvertFromProvider(Json));
        Assert.Equal("GOCSPX-secret", StoredSecret.Text(provider).ConvertFromProvider("GOCSPX-secret"));
    }

    [Fact]
    public void A_second_process_reads_the_same_key_directory()
    {
        var directory = Directory.CreateTempSubdirectory("dp-keys-");
        try
        {
            var api = StoredSecret.Text(DataProtectionProvider.Create(directory));
            var worker = StoredSecret.Text(DataProtectionProvider.Create(directory));

            Assert.Equal("value", worker.ConvertFromProvider(api.ConvertToProvider("value")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_lost_key_yields_an_empty_value_rather_than_an_exception()
    {
        var stored = StoredSecret.Json(new EphemeralDataProtectionProvider()).ConvertToProvider(Json);

        Assert.Equal("{}", StoredSecret.Json(new EphemeralDataProtectionProvider()).ConvertFromProvider(stored));
    }
}
