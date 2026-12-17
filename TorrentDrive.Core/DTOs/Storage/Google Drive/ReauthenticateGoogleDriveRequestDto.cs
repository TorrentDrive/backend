namespace TorrentDrive.Core.DTOs.Storage.GoogleDrive
{
    public record ReauthenticateGoogleDriveRequestDto
    {
        public int? CredentialId { get; init; }
    }
}
