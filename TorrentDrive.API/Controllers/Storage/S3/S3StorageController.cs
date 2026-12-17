using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TorrentDrive.API.Extensions;
using TorrentDrive.Core.DTOs.Storage;
using TorrentDrive.Core.Interfaces;

namespace TorrentDrive.API.Controllers.Storage.S3
{
    [Route("api/storage/s3")]
    [Authorize]
    [EnableRateLimiting(RateLimitingExtensions.S3)]
    public class S3StorageController(IS3StorageService s3StorageService) : BaseApiController
    {
        [HttpPost("configure")]
        public async Task<IActionResult> ConfigureS3([FromBody] ConfigureS3RequestDto request)
        {
            var result = await s3StorageService.ConfigureS3StorageAsync(
                UserId,
                request.ProfileName,
                request.S3Endpoint,
                request.S3AccessKey,
                request.S3SecretKey,
                request.S3BucketName,
                request.S3Region,
                request.SetAsDefault);

            return Ok(result);
        }
    }
}
