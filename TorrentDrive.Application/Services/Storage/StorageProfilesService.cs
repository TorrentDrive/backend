using System.Text.Json;
using TorrentDrive.Core.DTOs.Storage;
using TorrentDrive.Core.DTOs.Storage.GoogleDrive;
using TorrentDrive.Core.Entities.Jobs;
using TorrentDrive.Core.Enums;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;

namespace TorrentDrive.Application.Services.Storage
{
    public class StorageProfilesService(IUnitOfWork unitOfWork, IJobService jobService) : IStorageProfilesService
    {
        public async Task<List<StorageProfileDto>> GetStorageProfilesAsync(int userId)
        {
            var profiles = await unitOfWork.Repository<UserStorageProfile>().ListAsync(
                p => p.UserId == userId && p.IsActive);

            return profiles
                .OrderBy(p => p.IsDefault ? 0 : 1)
                .ThenBy(p => p.CreatedAt)
                .Select(p => new StorageProfileDto
                {
                    Id = p.Id,
                    ProfileName = p.ProfileName,
                    ProviderType = p.ProviderType.ToString(),
                    Email = p.Email,
                    IsDefault = p.IsDefault,
                    IsActive = p.IsActive,
                    NeedsReauth = p.NeedsReauth,
                    IsConfigured = IsProfileConfigured(p),
                    OAuthCredentialId = p.OAuthCredentialId,
                    HealthStatus = p.HealthStatus,
                    IsUsable = IsUsable(p),
                    HealthMessage = p.LastHealthError,
                    LastHealthCheckAt = p.LastHealthCheckAt,
                    QuotaTotalBytes = p.QuotaTotalBytes,
                    QuotaUsedBytes = p.QuotaUsedBytes,
                    QuotaFreeBytes = p.QuotaFreeBytes,
                    CreatedAt = p.CreatedAt
                }).ToList();
        }

        public async Task<StorageProfileDetailDto> GetStorageProfileAsync(int userId, int id)
        {
            var profile = await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.Id == id && p.UserId == userId && p.IsActive);

            if (profile == null)
                throw new NotFoundException("ProfileNotFound", "Storage profile not found");

            return new StorageProfileDetailDto
            {
                Id = profile.Id,
                ProfileName = profile.ProfileName,
                ProviderType = profile.ProviderType.ToString(),
                Email = profile.Email,
                IsDefault = profile.IsDefault,
                IsActive = profile.IsActive,
                NeedsReauth = profile.NeedsReauth,
                IsConfigured = IsProfileConfigured(profile),
                OAuthCredentialId = profile.OAuthCredentialId,
                HealthStatus = profile.HealthStatus,
                IsUsable = IsUsable(profile),
                HealthMessage = profile.LastHealthError,
                LastHealthCheckAt = profile.LastHealthCheckAt,
                QuotaTotalBytes = profile.QuotaTotalBytes,
                QuotaUsedBytes = profile.QuotaUsedBytes,
                QuotaFreeBytes = profile.QuotaFreeBytes,
                CreatedAt = profile.CreatedAt,
                UpdatedAt = profile.UpdatedAt
            };
        }

        public async Task SetDefaultProfileAsync(int userId, int id)
        {
            var profile = await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.Id == id && p.UserId == userId && p.IsActive);

            if (profile == null)
                throw new NotFoundException("ProfileNotFound", "Storage profile not found");

            var allProfiles = await unitOfWork.Repository<UserStorageProfile>().ListAsync(
                p => p.UserId == userId && p.IsActive);

            foreach (var p in allProfiles)
                p.IsDefault = false;

            profile.IsDefault = true;
            await unitOfWork.Complete();
        }

        public async Task DisconnectProfileAsync(int userId, int id)
        {
            var profile = await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.Id == id && p.UserId == userId);

            if (profile == null)
                throw new NotFoundException("ProfileNotFound", "Storage profile not found");

            if (!profile.IsActive)
                throw new ConflictException("AlreadyDisconnected", "Storage profile is already disconnected");

            var replacement = await RerouteOrRejectActiveJobsAsync(userId, profile, "disconnect");

            var wasDefault = profile.IsDefault;
            profile.IsActive = false;
            profile.IsDefault = false;

            if (wasDefault && replacement != null)
                replacement.IsDefault = true;

            await unitOfWork.Complete();
        }

        public async Task DeleteStorageProfileAsync(int userId, int profileId)
        {
            var profile = await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(p => p.Id == profileId && p.UserId == userId);

            if (profile == null)
                throw new NotFoundException("ProfileNotFound", "Storage profile not found");

            var replacement = await RerouteOrRejectActiveJobsAsync(userId, profile, "delete");

            var wasDefault = profile.IsDefault;
            profile.IsActive = false;
            profile.IsDefault = false;

            if (wasDefault && replacement != null)
                replacement.IsDefault = true;

            await unitOfWork.Complete();
        }

        private async Task<UserStorageProfile?> RerouteOrRejectActiveJobsAsync(int userId, UserStorageProfile profile, string verb)
        {
            var activeJobs = await jobService.GetActiveJobsByStorageProfileIdAsync(profile.Id);
            if (activeJobs == null || activeJobs.Count == 0)
                return null;

            var uploadingCount = activeJobs.Count(j => j.Status == JobStatus.UPLOADING);
            if (uploadingCount > 0)
            {
                throw new BusinessRuleException(
                    "ProfileInUse",
                    $"Cannot {verb} \"{profile.ProfileName}\" while {uploadingCount} job(s) are actively uploading to it. Wait for the upload to finish or cancel the job first.");
            }

            var pinnedCount = activeJobs.Count(j => !j.AllowStorageFailover);
            if (pinnedCount > 0)
            {
                throw new BusinessRuleException(
                    "ProfileInUse",
                    $"Cannot {verb} \"{profile.ProfileName}\" while {pinnedCount} active job(s) are pinned to it. Unpin or reassign those jobs first.");
            }

            var candidates = await unitOfWork.Repository<UserStorageProfile>().ListAsync(
                p => p.UserId == userId
                     && p.Id != profile.Id
                     && p.IsActive
                     && p.ProviderType == profile.ProviderType);

            var replacement = candidates
                .Where(p => IsUsable(p) && IsProfileConfigured(p))
                .OrderBy(p => p.IsDefault ? 0 : 1)
                .ThenBy(p => p.HealthStatus == StorageHealthStatus.Healthy ? 0 : 1)
                .ThenBy(p => p.CreatedAt)
                .FirstOrDefault();

            if (replacement == null)
            {
                throw new BusinessRuleException(
                    "ProfileInUse",
                    $"Cannot {verb} \"{profile.ProfileName}\" while {activeJobs.Count} active job(s) are assigned to it and no other healthy {profile.ProviderType} profile is connected. Reconnect this profile in place, or connect another {profile.ProviderType} profile first.");
            }

            foreach (var job in activeJobs)
            {
                job.OriginalStorageProfileId ??= job.StorageProfileId;
                job.StorageProfileId = replacement.Id;
                job.LastRouteReason = StorageRouteReason.FailoverInactive;
            }

            return replacement;
        }

        public async Task<UserStorageProfile?> GetDefaultStorageProfileAsync(int userId)
        {
            return await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.UserId == userId && p.IsActive && p.IsDefault);
        }

        public async Task<UserStorageProfile> Add(UserStorageProfile userStorageProfile)
        {
            unitOfWork.Repository<UserStorageProfile>().Add(userStorageProfile);
            await unitOfWork.Complete();
            return userStorageProfile;
        }

        /// <summary>
        /// Whether the last known health state allows an upload. This reads persisted
        /// state only — call IStorageProfileHealthService for a live probe.
        /// </summary>
        private static bool IsUsable(UserStorageProfile profile) =>
            profile.IsActive &&
            !profile.NeedsReauth &&
            profile.HealthStatus != StorageHealthStatus.Unhealthy;

        private static bool IsProfileConfigured(UserStorageProfile profile)
        {
            if (profile.ProviderType != StorageProviderType.GoogleDrive)
                return true;

            try
            {
                var credentials = JsonSerializer.Deserialize<GoogleDriveCredentials>(profile.CredentialsJson);
                return credentials != null && !string.IsNullOrEmpty(credentials.RefreshToken);
            }
            catch
            {
                return false;
            }
        }

        public async Task<UserStorageProfile?> GetProfileBySpecAsync(int userId, int profileId, bool activeOnly = true)
        {
            return activeOnly
                ? await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(p => p.Id == profileId && p.UserId == userId && p.IsActive)
                : await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(p => p.Id == profileId && p.UserId == userId);
        }

        public async Task<UserStorageProfile?> FindActiveGoogleDriveProfileByEmailAsync(int userId, string email)
        {
            var normalized = email.ToLower();
            return await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.UserId == userId
                     && p.ProviderType == StorageProviderType.GoogleDrive
                     && p.IsActive
                     && p.Email != null
                     && p.Email.ToLower() == normalized);
        }

        public async Task<bool> HasDuplicateEmailAsync(int userId, int excludeProfileId, string email)
        {
            var duplicate = await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.UserId == userId
                    && p.Id != excludeProfileId
                    && p.ProviderType == StorageProviderType.GoogleDrive
                    && p.IsActive
                    && p.Email != null
                    && p.Email.ToLower() == email.ToLower());
            return duplicate != null;
        }

        public Task<UserStorageProfile> AddWithoutSaveAsync(UserStorageProfile profile)
        {
            unitOfWork.Repository<UserStorageProfile>().Add(profile);
            return Task.FromResult(profile);
        }

        public async Task<bool> HasDefaultProfile(int userId)
        {
            return await unitOfWork.Repository<UserStorageProfile>().FirstOrDefaultAsync(
                p => p.UserId == userId && p.IsDefault && p.IsActive) != null;
        }

        public async Task Save()
        {
            await unitOfWork.Complete();
        }
    }
}
