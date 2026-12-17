using TorrentDrive.Core.DTOs.OAuth;
using TorrentDrive.Core.DTOs.Storage.GoogleDrive;

namespace TorrentDrive.Core.Interfaces
{
    public interface IGoogleDriveAuthService
    {
        Task<SavedCredentialsDto> SaveCredentialsAsync(int userId, SaveGoogleDriveCredentialsRequestDto request);

        /// <summary>
        /// List all saved OAuth app credentials for a user.
        /// </summary>
        Task<List<OAuthCredentialDto>> GetCredentialsAsync(int userId);

        /// <summary>
        /// Connect a new Google Drive account: creates profile + starts OAuth flow in one step.
        /// Returns the Google authorization URL.
        /// </summary>
        Task<string> ConnectAsync(int userId, ConnectGoogleDriveRequestDto request);

        /// <summary>
        /// Re-initiate OAuth consent flow for an existing Google Drive profile.
        /// Uses <paramref name="credentialId"/> when provided, otherwise the profile's linked OAuthCredential.
        /// </summary>
        Task<string> ReauthenticateAsync(int userId, int profileId, int? credentialId = null);

        /// <summary>
        /// Handle OAuth callback, exchange code for tokens, and update the storage profile.
        /// </summary>
        Task<int> HandleOAuthCallbackAsync(string code, string state);
    }
}
