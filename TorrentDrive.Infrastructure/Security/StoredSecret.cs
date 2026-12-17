using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Serilog;

namespace TorrentDrive.Infrastructure.Security
{
    /// <summary>
    /// Encrypts credential columns at rest. A value without the prefix is a row written
    /// before encryption existed and is read as it is.
    /// </summary>
    public static class StoredSecret
    {
        public const string Prefix = "enc:v1:";

        private const string Purpose = "TorrentDrive.StoredCredentials.v1";

        /// <summary>For text columns.</summary>
        public static ValueConverter<string, string> Text(IDataProtectionProvider provider)
        {
            var protector = provider.CreateProtector(Purpose);
            return new(
                value => Prefix + protector.Protect(value),
                stored => Read(protector, stored, string.Empty));
        }

        /// <summary>For jsonb columns: the ciphertext is stored as a JSON string.</summary>
        public static ValueConverter<string, string> Json(IDataProtectionProvider provider)
        {
            var protector = provider.CreateProtector(Purpose);
            return new(
                value => JsonSerializer.Serialize(Prefix + protector.Protect(value), (JsonSerializerOptions?)null),
                stored => stored.StartsWith('"')
                    ? Read(protector, JsonSerializer.Deserialize<string>(stored, (JsonSerializerOptions?)null)!, "{}")
                    : stored);
        }

        private static string Read(IDataProtector protector, string stored, string ifUnreadable)
        {
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;

            try
            {
                return protector.Unprotect(stored[Prefix.Length..]);
            }
            catch (CryptographicException ex)
            {
                // Throwing would break every page that lists profiles, including the one
                // used to delete and re-add the broken connection.
                Log.Error(ex, "A stored credential could not be decrypted. Check that Security:DataProtectionKeysPath points at the original key directory.");
                return ifUnreadable;
            }
        }
    }
}
