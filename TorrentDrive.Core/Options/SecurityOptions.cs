using TorrentDrive.Core.Configuration;

namespace TorrentDrive.Core.Options
{
    /// <summary>Bound from the "Security" section.</summary>
    public class SecurityOptions
    {
        public const string SectionName = "Security";

        /// <summary>Name of the HttpClient that refuses internal destinations and redirects.</summary>
        public const string SafeExternalClient = "SafeExternal";

        [ConfigDoc("SECURITY_ALLOWED_INTERNAL_HOSTS",
            Description = "Comma-separated host names or IP addresses on a private network that may be reached, for example a self-hosted MinIO.",
            Default = "empty; every internal destination is blocked")]
        public string AllowedInternalHosts { get; set; } = string.Empty;

        [ConfigDoc("SECURITY_ALLOW_INSECURE_S3_HTTP",
            Description = "Allow http:// S3 endpoints. Credentials and data then cross the network unencrypted.",
            Default = "false")]
        public bool AllowInsecureS3Http { get; set; }

        [ConfigDoc("SECURITY_DATA_PROTECTION_KEYS_PATH",
            Description = "Directory holding the keys that encrypt stored S3 and OAuth credentials. Must be a persistent volume shared by the API and every worker. Losing it means reconnecting every storage account.",
            Default = "/data/postgres/dp-keys in the all-in-one image; required in other containers")]
        public string DataProtectionKeysPath { get; set; } = string.Empty;
    }
}
