using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;
using Serilog.Debugging;
using Serilog.Sinks.Grafana.Loki;
using StackExchange.Redis;
using Hangfire;
using Hangfire.PostgreSql;
using TorrentDrive.Infrastructure.Data;
using TorrentDrive.Infrastructure.Repositories;
using TorrentDrive.Infrastructure.Interceptors;
using TorrentDrive.Infrastructure.Services.Redis;
using TorrentDrive.Core.Interfaces;
using System.Net.Http.Headers;
using System.Text;

namespace TorrentDrive.Infrastructure.Extensions
{
    public static class SharedConfigurationExtensions
    {
        /// <summary>
        /// Configures Serilog with Console and Grafana Loki sinks
        /// </summary>
        public static void ConfigureSharedSerilog(this IConfiguration configuration, string serviceName, string environment)
        {
            // Enable Serilog internal debugging
            SelfLog.Enable(msg => Console.WriteLine($"[SERILOG ERROR] {msg}"));
            
            var isDevelopment = environment?.Equals("Development", StringComparison.OrdinalIgnoreCase) == true;
            
            var loggerConfig = new LoggerConfiguration()
                .MinimumLevel.Is(isDevelopment ? LogEventLevel.Debug : LogEventLevel.Information)
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
                .MinimumLevel.Override("System", LogEventLevel.Warning)
                .MinimumLevel.Override("Hangfire", LogEventLevel.Information)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.WithThreadId()
                .Enrich.WithProperty("service", serviceName)
                .Enrich.WithProperty("env", environment ?? "unknown")
                .WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}"
                );

            // Configure Loki sink - supports both local (no auth) and cloud (with auth)
            var lokiUrl = configuration["Observability:LokiUrl"] ?? "http://loki:3100";
            var lokiUser = configuration["Observability:LokiUsername"];
            var lokiKey = configuration["Observability:LokiApiKey"];

            if (!string.IsNullOrEmpty(lokiUrl))
            {
                var isLocalLoki = lokiUrl.Contains("localhost") || lokiUrl.Contains("loki:3100");

                if (!isLocalLoki && !string.IsNullOrEmpty(lokiUser) && !string.IsNullOrEmpty(lokiKey))
                {
                    // Cloud Loki with authentication
                    TestLokiConnection(lokiUrl, lokiUser, lokiKey, serviceName, environment).Wait();

                    loggerConfig.WriteTo.GrafanaLoki(
                        lokiUrl,
                        credentials: new LokiCredentials { Login = lokiUser, Password = lokiKey },
                        labels: new[]
                        {
                            new LokiLabel { Key = "app", Value = "torrentdrive" },
                            new LokiLabel { Key = "service", Value = serviceName },
                            new LokiLabel { Key = "env", Value = environment ?? "unknown" }
                        },
                        propertiesAsLabels: new[] { "level" },
                        batchPostingLimit: 5,
                        period: TimeSpan.FromSeconds(1)
                    );
                }
                else if (isLocalLoki)
                {
                    // Local Loki without authentication
                    loggerConfig.WriteTo.GrafanaLoki(
                        lokiUrl,
                        labels: new[]
                        {
                            new LokiLabel { Key = "app", Value = "torrentdrive" },
                            new LokiLabel { Key = "service", Value = serviceName },
                            new LokiLabel { Key = "env", Value = environment ?? "unknown" }
                        },
                        propertiesAsLabels: new[] { "level" },
                        batchPostingLimit: 10,
                        period: TimeSpan.FromSeconds(2)
                    );

                    Console.WriteLine($"[LOKI] Configured for local Loki at {lokiUrl}");
                }
            }

            Log.Logger = loggerConfig.CreateLogger();
        }
        
        /// <summary>
        /// Tests Loki connection by sending a test log directly via HTTP
        /// </summary>
        private static async Task TestLokiConnection(string lokiUrl, string lokiUser, string lokiKey, string serviceName, string? environment)
        {
            try
            {
                using var client = new HttpClient();
                
                // Set Basic Auth
                var authBytes = Encoding.UTF8.GetBytes($"{lokiUser}:{lokiKey}");
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(authBytes));
                
                // Build the full Loki push URL (the sink adds this automatically)
                var pushUrl = lokiUrl.TrimEnd('/') + "/loki/api/v1/push";
                
                // Create test log payload
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000; // nanoseconds
                var payload = $$"""
                {
                    "streams": [{
                        "stream": {
                            "app": "torrentdrive",
                            "service": "{{serviceName}}",
                            "env": "{{environment ?? "unknown"}}",
                            "level": "Information"
                        },
                        "values": [
                            ["{{timestamp}}", "Loki connection test from {{serviceName}}"]
                        ]
                    }]
                }
                """;
                
                var content = new StringContent(payload, Encoding.UTF8, "application/json");
                var response = await client.PostAsync(pushUrl, content);
                
                if (response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[LOKI] ✅ Test log sent successfully to {pushUrl}");
                }
                else
                {
                    var error = await response.Content.ReadAsStringAsync();
                    Console.WriteLine($"[LOKI] ❌ Failed: {response.StatusCode} - {error}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LOKI] ❌ Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Configures Database and Repositories
        /// </summary>
        public static IServiceCollection AddSharedDatabase(this IServiceCollection services, IConfiguration config)
        {
            services.AddCredentialEncryption(config);

            services.AddDbContext<ApplicationDbContext>(options =>
            {
                var interceptor = new UpdateAuditableEntitiesInterceptor();
                options.UseNpgsql(config.GetConnectionString("DefaultConnection"))
                       .AddInterceptors(interceptor);
            });

            services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
            services.AddScoped<IUnitOfWork, UnitOfWork>();

            return services;
        }

        /// <summary>
        /// Data Protection keys for credentials at rest. The API and every worker must read
        /// the same directory, or one process cannot decrypt what another wrote.
        /// </summary>
        private static void AddCredentialEncryption(this IServiceCollection services, IConfiguration config)
        {
            var dataProtection = services.AddDataProtection().SetApplicationName("TorrentDrive");
            var keysPath = config["Security:DataProtectionKeysPath"];

            if (!string.IsNullOrWhiteSpace(keysPath))
            {
                dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
            }
            else if (config.GetValue<bool>("DOTNET_RUNNING_IN_CONTAINER"))
            {
                // The default location is inside the container and is deleted with it,
                // taking every stored credential along.
                throw new InvalidOperationException(
                    "Security:DataProtectionKeysPath is not set. Mount a persistent volume shared by the API and " +
                    "all workers and point Security__DataProtectionKeysPath at it.");
            }
        }

        /// <summary>
        /// Configures Redis connection and services
        /// </summary>
        public static IServiceCollection AddSharedRedis(this IServiceCollection services, IConfiguration config)
        {
            var redisConn = config["Redis:ConnectionString"] ?? "localhost:47400";

            // Parse connection string and configure timeouts for cloud Redis
            var configurationOptions = ConfigurationOptions.Parse(redisConn);
            
            // Set timeout values suitable for cloud Redis (RedisLabs)
            configurationOptions.SyncTimeout = 15000; // 15 seconds for synchronous operations
            configurationOptions.AsyncTimeout = 15000; // 15 seconds for async operations like XREADGROUP
            configurationOptions.ConnectTimeout = 10000; // 10 seconds for initial connection
            
            // Enable keep-alive for better connection stability
            configurationOptions.KeepAlive = 60; // Send keep-alive every 60 seconds
            
            // Configure retry policy for transient failures
            configurationOptions.ReconnectRetryPolicy = new ExponentialRetry(1000); // Retry with exponential backoff starting at 1 second
            
            // Abort on connect fail to prevent hanging connections
            configurationOptions.AbortOnConnectFail = false;

            services.AddSingleton<IConnectionMultiplexer>(ConnectionMultiplexer.Connect(configurationOptions));
            services.AddSingleton<IRedisCacheService, RedisCacheService>();
            services.AddScoped<IRedisLockService, RedisLockService>();

            return services;
        }

        /// <summary>
        /// Configures Hangfire with PostgreSQL storage
        /// </summary>
        public static IServiceCollection AddSharedHangfireBase(this IServiceCollection services, IConfiguration config, Action<IGlobalConfiguration>? extraConfig = null)
        {
            var connString = config.GetConnectionString("DefaultConnection");

            services.AddHangfire((provider, hfConfig) =>
            {
                hfConfig.UseSimpleAssemblyNameTypeSerializer()
                        .UseRecommendedSerializerSettings()
                        .UsePostgreSqlStorage(options => options.UseNpgsqlConnection(connString), new()
                        {
                            InvisibilityTimeout = TimeSpan.FromHours(24),
                            QueuePollInterval = TimeSpan.FromSeconds(1)
                        });

                extraConfig?.Invoke(hfConfig);
            });

            return services;
        }

        /// <summary>
        /// Configures Hangfire Server for Workers
        /// </summary>
        public static IServiceCollection AddSharedHangfireServer(this IServiceCollection services, IConfiguration configuration, string[] queues)
        {
            // Get worker count from configuration, default to 10 to avoid connection exhaustion
            var workerCount = configuration.GetValue<int>("Hangfire:WorkerCount", 10);

            services.AddHangfireServer(options =>
            {
                options.WorkerCount = workerCount;
                options.ServerTimeout = TimeSpan.FromMinutes(2);
                options.HeartbeatInterval = TimeSpan.FromSeconds(30);
                options.SchedulePollingInterval = TimeSpan.FromSeconds(10);
                options.Queues = queues;
            });
            return services;
        }
    }
}
