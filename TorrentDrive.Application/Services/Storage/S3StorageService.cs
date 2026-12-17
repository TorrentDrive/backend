using TorrentDrive.Application.Validators;
using TorrentDrive.Core.DTOs.Storage;
using TorrentDrive.Core.Entities.Jobs;
using TorrentDrive.Core.Enums;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;

namespace TorrentDrive.Application.Services.Storage
{
    public class S3StorageService(IUnitOfWork unitOfWork, IOutboundUrlValidator outboundUrlValidator) : IS3StorageService
    {
        public async Task<StorageProfileResultDto> ConfigureS3StorageAsync(
            int userId,
            string profileName,
            string s3Endpoint,
            string s3AccessKey,
            string s3SecretKey,
            string s3BucketName,
            string s3Region,
            bool setAsDefault)
        {
            StorageProfileValidator.ValidateProfileName(profileName);

            if (string.IsNullOrWhiteSpace(s3Endpoint))
                throw new ValidationException("InvalidS3Config", "S3 endpoint is required");

            if (string.IsNullOrWhiteSpace(s3BucketName))
                throw new ValidationException("InvalidS3Config", "S3 bucket name is required");

            if (string.IsNullOrWhiteSpace(s3AccessKey))
                throw new ValidationException("InvalidS3Config", "S3 access key is required");

            if (string.IsNullOrWhiteSpace(s3SecretKey))
                throw new ValidationException("InvalidS3Config", "S3 secret key is required");

            if (string.IsNullOrWhiteSpace(s3Region))
                throw new ValidationException("InvalidS3Config", "S3 region is required");

            outboundUrlValidator.ValidateS3Endpoint(s3Endpoint);
            StorageProfileValidator.ValidateS3BucketName(s3BucketName);

            var credentialsJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                endpoint = s3Endpoint,
                accessKey = s3AccessKey,
                secretKey = s3SecretKey,
                bucketName = s3BucketName,
                region = s3Region
            });

            if (setAsDefault)
            {
                var allProfiles = await unitOfWork.Repository<UserStorageProfile>().ListAsync(p => p.UserId == userId && p.IsActive);
                foreach (var p in allProfiles)
                    p.IsDefault = false;
            }

            var profile = new UserStorageProfile
            {
                UserId = userId,
                ProfileName = profileName,
                ProviderType = StorageProviderType.S3,
                CredentialsJson = credentialsJson,
                IsDefault = setAsDefault,
                IsActive = true
            };

            unitOfWork.Repository<UserStorageProfile>().Add(profile);
            await unitOfWork.Complete();

            return new StorageProfileResultDto
            {
                Success = true,
                StorageProfileId = profile.Id,
                Message = "S3 storage configured successfully"
            };
        }
    }
}
