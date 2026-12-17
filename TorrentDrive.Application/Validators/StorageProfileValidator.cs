using System.Text.RegularExpressions;
using TorrentDrive.Core.Exceptions;

namespace TorrentDrive.Application.Validators
{
    public static partial class StorageProfileValidator
    {
        public static void ValidateProfileName(string? profileName)
        {
            if (string.IsNullOrWhiteSpace(profileName))
                throw new ValidationException("InvalidProfileName", "Profile name cannot be empty");

            var trimmed = profileName.Trim();

            if (trimmed.Length < 3)
                throw new ValidationException("ProfileNameTooShort", "Profile name must be at least 3 characters");

            if (trimmed.Length > 50)
                throw new ValidationException("ProfileNameTooLong", "Profile name must be at most 50 characters");

            if (!AllowedProfileNamePattern().IsMatch(trimmed))
                throw new ValidationException("InvalidProfileName", "Profile name can only contain letters, numbers, spaces, hyphens, and underscores");
        }

        public static void ValidateGoogleDriveCredentials(string? clientId, string? clientSecret, string? redirectUri)
        {
            if (string.IsNullOrEmpty(clientId) || !clientId.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase))
                throw new ValidationException("InvalidClientId", "Invalid Google Client ID format. It should end with .apps.googleusercontent.com");

            if (string.IsNullOrWhiteSpace(clientSecret))
                throw new ValidationException("InvalidClientSecret", "Client Secret is required");

            if (string.IsNullOrWhiteSpace(redirectUri))
                throw new ValidationException("InvalidRedirectUri", "Redirect URI is required");
        }

        public static void ValidateS3BucketName(string? bucketName)
        {
            if (bucketName == null || !BucketNamePattern().IsMatch(bucketName) || bucketName.Contains(".."))
                throw new ValidationException("InvalidS3BucketName",
                    "Bucket name must be 3-63 lowercase letters, numbers, dots or hyphens, start and end with a letter or number, and contain no '..'");
        }

        /// <summary>
        /// The looser rule applied when connecting: profiles saved before the strict rule
        /// keep working, but none of them can steer the request path.
        /// </summary>
        public static bool IsPathSafeBucketName(string? bucketName) =>
            !string.IsNullOrWhiteSpace(bucketName) &&
            !bucketName.Contains("..") &&
            !bucketName.Any(c => char.IsControl(c) || c is '/' or '\\' or '?' or '#' or '%');

        [GeneratedRegex(@"^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]\z")]
        private static partial Regex BucketNamePattern();

        [GeneratedRegex(@"^[a-zA-Z0-9\s\-_]+$")]
        private static partial Regex AllowedProfileNamePattern();
    }
}
