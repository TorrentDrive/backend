using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TorrentDrive.Infrastructure.Data;

namespace TorrentDrive.Infrastructure.Security
{
    /// <summary>
    /// Encrypts credential rows written before encryption at rest. Finds only plaintext
    /// rows, so after the first run it changes nothing.
    /// </summary>
    public static class CredentialEncryptionMigrator
    {
        public static async Task RunAsync(ApplicationDbContext context, ILogger logger, CancellationToken cancellationToken = default)
        {
            var profileIds = await context.Database
                .SqlQueryRaw<int>("""SELECT "Id" AS "Value" FROM dev."UserStorageProfiles" WHERE "CredentialsJson"::text NOT LIKE '"enc:v1:%'""")
                .ToListAsync(cancellationToken);
            var credentialIds = await context.Database
                .SqlQueryRaw<int>("""SELECT "Id" AS "Value" FROM dev."UserOAuthCredentials" WHERE "ClientSecret" NOT LIKE 'enc:v1:%'""")
                .ToListAsync(cancellationToken);

            if (profileIds.Count == 0 && credentialIds.Count == 0) return;

            foreach (var profile in await context.UserStorageProfiles.Where(p => profileIds.Contains(p.Id)).ToListAsync(cancellationToken))
                context.Entry(profile).Property(p => p.CredentialsJson).IsModified = true;

            foreach (var credential in await context.UserOAuthCredentials.Where(c => credentialIds.Contains(c.Id)).ToListAsync(cancellationToken))
                context.Entry(credential).Property(c => c.ClientSecret).IsModified = true;

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Encrypted stored credentials | StorageProfiles: {Profiles} | OAuthCredentials: {Credentials}",
                profileIds.Count, credentialIds.Count);
        }
    }
}
