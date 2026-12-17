using Amazon.Runtime;
using Amazon.S3;
using TorrentDrive.Application.Validators;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;

namespace TorrentDrive.Infrastructure.Security
{
    /// <summary>The only way this codebase builds an S3 client.</summary>
    public static class GuardedS3Client
    {
        public static AmazonS3Client Create(
            IOutboundUrlValidator validator,
            string endpoint,
            string accessKey,
            string secretKey,
            string bucketName,
            TimeSpan? timeout = null,
            int? maxErrorRetry = null)
        {
            // Stored profiles predate write-time validation, so both are checked again.
            validator.ValidateS3Endpoint(endpoint);

            if (!StorageProfileValidator.IsPathSafeBucketName(bucketName))
                throw new ValidationException("InvalidS3Config", "S3 bucket name must not contain path characters");

            var config = new AmazonS3Config
            {
                ServiceURL = endpoint,
                ForcePathStyle = true,
                AllowAutoRedirect = false,
                HttpClientFactory = new Factory(validator.SharedHandler, timeout)
            };

            if (timeout.HasValue) config.Timeout = timeout;
            if (maxErrorRetry.HasValue) config.MaxErrorRetry = maxErrorRetry.Value;

            return new AmazonS3Client(accessKey, secretKey, config);
        }

        private sealed class Factory(HttpMessageHandler handler, TimeSpan? timeout) : Amazon.Runtime.HttpClientFactory
        {
            public override HttpClient CreateHttpClient(IClientConfig clientConfig)
            {
                var client = new HttpClient(handler, disposeHandler: false);
                if (timeout.HasValue) client.Timeout = timeout.Value;
                return client;
            }

            public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

            public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;
        }
    }
}
