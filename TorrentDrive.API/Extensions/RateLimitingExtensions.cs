using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace TorrentDrive.API.Extensions
{
    public static class RateLimitingExtensions
    {
        public const string Login = "login";
        public const string S3 = "s3";
        public const string HealthCheck = "health-check";
        public const string Analyze = "analyze";

        public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
        {
            return services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.OnRejected = async (context, cancellationToken) =>
                    await context.HttpContext.Response.WriteAsJsonAsync(new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "RateLimited",
                        Detail = "Too many requests. Wait a minute and try again.",
                        Extensions = { ["code"] = "RateLimited" }
                    }, cancellationToken);

                // ponytail: keyed on the socket address. Behind the frontend proxy that is
                // one address, so this caps login attempts for the whole instance. Keying on
                // X-Forwarded-For needs a trusted-proxy list, or anyone can spoof past it.
                options.AddPolicy(Login, context => RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => Window(10)));

                options.AddPolicy(S3, context => RateLimitPartition.GetFixedWindowLimiter(
                    User(context), _ => Window(20)));

                // Cached health reads are free; only a live provider call is counted.
                options.AddPolicy(HealthCheck, context =>
                    HttpMethods.IsGet(context.Request.Method) &&
                    !string.Equals(context.Request.Query["refresh"], "true", StringComparison.OrdinalIgnoreCase)
                        ? RateLimitPartition.GetNoLimiter("cached")
                        : RateLimitPartition.GetFixedWindowLimiter(User(context), _ => Window(20)));

                // A burst large enough for a batch of torrent files, then 30 a minute.
                options.AddPolicy(Analyze, context => RateLimitPartition.GetTokenBucketLimiter(
                    User(context),
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = 100,
                        TokensPerPeriod = 30,
                        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            });
        }

        private static string User(HttpContext context) =>
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";

        private static FixedWindowRateLimiterOptions Window(int permits) =>
            new() { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 };
    }
}
