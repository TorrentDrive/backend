using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TorrentDrive.API.Controllers.Storage;
using TorrentDrive.Application.Services;
using TorrentDrive.Application.Services.Storage;
using TorrentDrive.Core.DTOs.Storage;
using TorrentDrive.Core.DTOs.Storage.Google_Drive;
using TorrentDrive.Core.DTOs.Storage.GoogleDrive;
using TorrentDrive.Core.Entities;
using TorrentDrive.Core.Entities.Jobs;
using TorrentDrive.Core.Enums;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;
using TorrentDrive.Core.Options;
using TorrentDrive.Infrastructure.Services.Health;

namespace TorrentDrive.Tests;

public class StorageProfileLifecycleTests
{
    [Fact]
    public async Task Connect_does_not_persist_an_active_unconfigured_profile_before_oauth_completes()
    {
        var harness = new StorageHarness();

        await harness.GoogleDriveAuth.ConnectAsync(1, new ConnectGoogleDriveRequestDto
        {
            CredentialId = 2,
            ProfileName = "h20(new)",
            SetAsDefault = true
        });

        var profilesBeforeCallback = await harness.Profiles.GetStorageProfilesAsync(1);
        Assert.Empty(profilesBeforeCallback);
    }

    [Fact]
    public async Task Connect_creates_configured_healthy_profile_after_oauth_callback_succeeds()
    {
        var harness = new StorageHarness();

        var authUrl = await harness.GoogleDriveAuth.ConnectAsync(1, new ConnectGoogleDriveRequestDto
        {
            CredentialId = 2,
            ProfileName = "Primary Drive",
            SetAsDefault = true
        });
        var state = HttpUtility.ParseQueryString(new Uri(authUrl).Query)["state"]!;

        var profileId = await harness.GoogleDriveAuth.HandleOAuthCallbackAsync("oauth-code", state);

        var profiles = await harness.Profiles.GetStorageProfilesAsync(1);
        var created = Assert.Single(profiles);
        Assert.Equal(profileId, created.Id);
        Assert.Equal("Primary Drive", created.ProfileName);
        Assert.Equal("owner@gmail.com", created.Email);
        Assert.True(created.IsDefault);
        Assert.True(created.IsConfigured);
        Assert.False(created.NeedsReauth);
        Assert.Equal(StorageHealthStatus.Healthy, created.HealthStatus);
        Assert.Equal(2, created.OAuthCredentialId);
    }

    [Fact]
    public async Task Re_adding_same_google_account_reconnects_existing_affected_profile_with_active_jobs()
    {
        var harness = new StorageHarness();
        var affected = new UserStorageProfile
        {
            Id = 6,
            UserId = 1,
            ProfileName = "h20",
            ProviderType = StorageProviderType.GoogleDrive,
            Email = "owner@gmail.com",
            CredentialsJson = JsonSerializer.Serialize(new GoogleDriveCredentials
            {
                AccessToken = "old-access",
                RefreshToken = "old-refresh"
            }),
            IsActive = true,
            IsDefault = false,
            NeedsReauth = true,
            OAuthCredentialId = 1,
            HealthStatus = StorageHealthStatus.Unhealthy,
            LastHealthError = "Google Drive rejected the credentials for this account.",
            ConsecutiveFailures = 3
        };
        harness.ProfileRows.Add(affected);
        harness.JobRows.Add(new UserJob
        {
            Id = 124,
            UserId = 1,
            StorageProfileId = 6,
            Status = JobStatus.DOWNLOADING,
            AllowStorageFailover = true
        });

        var authUrl = await harness.GoogleDriveAuth.ConnectAsync(1, new ConnectGoogleDriveRequestDto
        {
            CredentialId = 2,
            ProfileName = "h20(new)",
            SetAsDefault = true
        });
        var state = HttpUtility.ParseQueryString(new Uri(authUrl).Query)["state"]!;

        var returnedProfileId = await harness.GoogleDriveAuth.HandleOAuthCallbackAsync("oauth-code", state);

        Assert.Equal(6, returnedProfileId);
        var activeProfiles = await harness.Profiles.GetStorageProfilesAsync(1);
        var single = Assert.Single(activeProfiles);
        Assert.Equal(6, single.Id);
        Assert.Equal("h20(new)", affected.ProfileName);
        Assert.True(affected.IsDefault);
        Assert.Equal(2, affected.OAuthCredentialId);
        Assert.Equal(StorageHealthStatus.Healthy, affected.HealthStatus);
        Assert.Null(affected.LastHealthError);
        Assert.False(affected.NeedsReauth);
        Assert.Contains("new-refresh-token", affected.CredentialsJson);
    }

    [Fact]
    public async Task Reauthenticate_allows_switching_to_a_different_saved_oauth_credential()
    {
        var harness = new StorageHarness();
        var affected = new UserStorageProfile
        {
            Id = 6,
            UserId = 1,
            ProfileName = "h20",
            ProviderType = StorageProviderType.GoogleDrive,
            Email = "owner@gmail.com",
            CredentialsJson = JsonSerializer.Serialize(new GoogleDriveCredentials { RefreshToken = "old-refresh" }),
            IsActive = true,
            IsDefault = true,
            NeedsReauth = true,
            OAuthCredentialId = 1,
            HealthStatus = StorageHealthStatus.Unhealthy
        };
        harness.ProfileRows.Add(affected);

        var authUrl = await harness.GoogleDriveAuth.ReauthenticateAsync(1, profileId: 6, credentialId: 2);
        Assert.Contains("client_id=new.apps.googleusercontent.com", authUrl);

        var state = HttpUtility.ParseQueryString(new Uri(authUrl).Query)["state"]!;
        var updatedId = await harness.GoogleDriveAuth.HandleOAuthCallbackAsync("oauth-code", state);

        Assert.Equal(6, updatedId);
        Assert.Equal(2, affected.OAuthCredentialId);
        Assert.Equal(StorageHealthStatus.Healthy, affected.HealthStatus);
        Assert.False(affected.NeedsReauth);
    }

    [Fact]
    public async Task Reauthenticate_endpoint_accepts_both_empty_body_and_explicit_credential_id_json()
    {
        int? capturedCredentialId = -1;
        var gdriveService = Stub<IGoogleDriveService>((method, args) =>
        {
            if (method.Name == nameof(IGoogleDriveService.ReauthenticateAsync))
            {
                capturedCredentialId = (int?)args![2];
                return Task.FromResult("https://accounts.google.com/o/oauth2/v2/auth?state=ok");
            }
            throw new NotSupportedException(method.Name);
        });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(gdriveService);
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestUserAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(GoogleDriveController).Assembly);

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var client = app.GetTestClient();

        // 1. Empty POST body (existing 1-click reconnect call)
        var emptyResp = await client.PostAsync("/api/storage/gdrive/6/reauthenticate", content: null);
        Assert.Equal(HttpStatusCode.OK, emptyResp.StatusCode);
        Assert.Null(capturedCredentialId);

        // 2. JSON POST body selecting credentialId = 2
        var jsonResp = await client.PostAsJsonAsync("/api/storage/gdrive/6/reauthenticate", new { credentialId = 2 });
        Assert.Equal(HttpStatusCode.OK, jsonResp.StatusCode);
        Assert.Equal(2, capturedCredentialId);
    }

    [Fact]
    public async Task Disconnect_reroutes_downloading_failover_jobs_when_another_healthy_profile_exists()
    {
        var harness = new StorageHarness();
        harness.ProfileRows.Add(new UserStorageProfile
        {
            Id = 6,
            UserId = 1,
            ProfileName = "h20",
            ProviderType = StorageProviderType.GoogleDrive,
            IsActive = true,
            IsDefault = true,
            HealthStatus = StorageHealthStatus.Unhealthy
        });
        harness.ProfileRows.Add(new UserStorageProfile
        {
            Id = 7,
            UserId = 1,
            ProfileName = "backup-drive",
            ProviderType = StorageProviderType.GoogleDrive,
            CredentialsJson = JsonSerializer.Serialize(new GoogleDriveCredentials { RefreshToken = "valid-rt" }),
            IsActive = true,
            IsDefault = false,
            HealthStatus = StorageHealthStatus.Healthy
        });
        var job = new UserJob
        {
            Id = 124,
            UserId = 1,
            StorageProfileId = 6,
            Status = JobStatus.DOWNLOADING,
            AllowStorageFailover = true
        };
        harness.JobRows.Add(job);

        await harness.Profiles.DisconnectProfileAsync(1, 6);

        Assert.False(harness.ProfileRows.Single(p => p.Id == 6).IsActive);
        Assert.True(harness.ProfileRows.Single(p => p.Id == 7).IsDefault);
        Assert.Equal(7, job.StorageProfileId);
        Assert.Equal(6, job.OriginalStorageProfileId);
        Assert.Equal(StorageRouteReason.FailoverInactive, job.LastRouteReason);
    }

    [Theory]
    [InlineData(JobStatus.DOWNLOADING, true, false)]
    [InlineData(JobStatus.UPLOADING, true, true)]
    [InlineData(JobStatus.DOWNLOADING, false, true)]
    public async Task Disconnect_blocks_with_actionable_message_when_jobs_cannot_be_rerouted(
        JobStatus status,
        bool allowFailover,
        bool hasHealthyReplacement)
    {
        var harness = new StorageHarness();
        harness.ProfileRows.Add(new UserStorageProfile
        {
            Id = 6,
            UserId = 1,
            ProfileName = "h20",
            ProviderType = StorageProviderType.GoogleDrive,
            IsActive = true,
            IsDefault = true,
            HealthStatus = StorageHealthStatus.Unhealthy
        });
        if (hasHealthyReplacement)
        {
            harness.ProfileRows.Add(new UserStorageProfile
            {
                Id = 7,
                UserId = 1,
                ProfileName = "backup-drive",
                ProviderType = StorageProviderType.GoogleDrive,
                CredentialsJson = JsonSerializer.Serialize(new GoogleDriveCredentials { RefreshToken = "valid-rt" }),
                IsActive = true,
                HealthStatus = StorageHealthStatus.Healthy
            });
        }
        harness.JobRows.Add(new UserJob
        {
            Id = 124,
            UserId = 1,
            StorageProfileId = 6,
            Status = status,
            AllowStorageFailover = allowFailover
        });

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => harness.Profiles.DisconnectProfileAsync(1, 6));
        Assert.Equal("ProfileInUse", ex.Code);
        Assert.Contains("h20", ex.Message);
        Assert.Contains("1", ex.Message);
        Assert.True(harness.ProfileRows.Single(p => p.Id == 6).IsActive);
    }

    [Theory]
    [InlineData("""{"error":{"code":403,"message":"Insufficient Permission"}}""", "Google Drive rejected the credentials")]
    [InlineData("""{"error":{"code":403,"errors":[{"reason":"accessNotConfigured"}],"message":"Google Drive API has not been used in project 123 before or it is disabled."}}""", "Google Drive API is not enabled")]
    public async Task GoogleDrive_health_probe_sets_NeedsReauth_when_google_rejects_credentials(
        string googleErrorBody,
        string expectedMessageFragment)
    {
        var profile = new UserStorageProfile
        {
            Id = 6,
            UserId = 1,
            ProfileName = "h20",
            ProviderType = StorageProviderType.GoogleDrive,
            CredentialsJson = JsonSerializer.Serialize(new GoogleDriveCredentials
            {
                AccessToken = "fresh-access-token",
                RefreshToken = "refresh-token",
                ExpiresAt = DateTime.UtcNow.AddHours(1).ToString("O")
            }),
            IsActive = true,
            NeedsReauth = false
        };

        var harness = new StorageHarness();
        harness.ProfileRows.Add(profile);

        var probe = new GoogleDriveHealthProbe(
            Stub<IGoogleDriveJobService>((method, _) =>
                method.Name == nameof(IGoogleDriveJobService.GetAccessTokenAsync)
                    ? Task.FromResult("fresh-access-token")
                    : throw new NotSupportedException()),
            new FakeHttpFactory(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent(googleErrorBody)
            }),
            NullLogger<GoogleDriveHealthProbe>.Instance);

        var healthService = new StorageProfileHealthService(
            harness,
            [probe],
            Stub<IRedisCacheService>((_, _) => Task.FromResult<string?>(null)),
            new FixedOptionsSnapshot<UploadRoutingOptions>(new UploadRoutingOptions()),
            NullLogger<StorageProfileHealthService>.Instance);

        var dto = await healthService.GetHealthAsync(profile, forceRefresh: true);

        Assert.Equal(StorageHealthStatus.Unhealthy, dto.Status);
        Assert.Contains(expectedMessageFragment, dto.Message);
        Assert.True(profile.NeedsReauth);
        Assert.True(dto.NeedsReauth);
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FunctionalProxy>();
        ((FunctionalProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private class FunctionalProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => throw new NotSupportedException();
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }

    private sealed class FakeHttpFactory(Func<HttpRequestMessage, HttpResponseMessage> responder) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(responder));

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(responder(request));
        }
    }

    private sealed class FixedOptionsSnapshot<T>(T value) : IOptionsSnapshot<T> where T : class
    {
        public T Value => value;
        public T Get(string? name) => value;
    }

    private sealed class StorageHarness : IUnitOfWork, IOAuthStateService, IOAuthService, IGoogleApiClient
    {
        private int _nextProfileId = 100;
        private readonly Dictionary<string, string> _states = new();

        public List<UserStorageProfile> ProfileRows { get; } = [];
        public List<UserJob> JobRows { get; } = [];
        public List<UserOAuthCredential> Credentials { get; } =
        [
            new() { Id = 1, UserId = 1, Name = "Old GCP", ClientId = "old.apps.googleusercontent.com", ClientSecret = "old-secret", RedirectUri = "https://example.com/cb" },
            new() { Id = 2, UserId = 1, Name = "New GCP", ClientId = "new.apps.googleusercontent.com", ClientSecret = "new-secret", RedirectUri = "https://example.com/cb" }
        ];

        public StorageProfilesService Profiles { get; }
        public GoogleDriveAuthService GoogleDriveAuth { get; }

        public StorageHarness()
        {
            var jobService = Stub<IJobService>((method, args) =>
            {
                if (method.Name == nameof(IJobService.GetActiveJobsByStorageProfileIdAsync))
                {
                    var profileId = (int)args![0]!;
                    IReadOnlyList<UserJob> active = JobRows
                        .Where(j => j.StorageProfileId == profileId &&
                                    j.Status is JobStatus.QUEUED or JobStatus.DOWNLOADING or JobStatus.PENDING_UPLOAD
                                        or JobStatus.UPLOADING or JobStatus.TORRENT_DOWNLOAD_RETRY or JobStatus.UPLOAD_RETRY)
                        .ToList();
                    return Task.FromResult(active);
                }
                throw new NotSupportedException(method.Name);
            });

            Profiles = new StorageProfilesService(this, jobService);

            var userService = Stub<IUserService>((method, args) =>
                method.Name == nameof(IUserService.GetUserByIdAsync)
                    ? Task.FromResult<User?>(new User { Id = (int)args![0]!, Email = "owner@gmail.com" })
                    : throw new NotSupportedException(method.Name));

            var healthService = Stub<IStorageProfileHealthService>((method, _) =>
                method.Name == nameof(IStorageProfileHealthService.InvalidateAsync)
                    ? Task.CompletedTask
                    : throw new NotSupportedException(method.Name));

            GoogleDriveAuth = new GoogleDriveAuthService(
                this,
                this,
                this,
                Profiles,
                userService,
                healthService,
                NullLogger<GoogleDriveAuthService>.Instance);
        }

        public IGenericRepository<T> Repository<T>() where T : BaseEntity
        {
            if (typeof(T) == typeof(UserStorageProfile))
                return (IGenericRepository<T>)(object)new InMemoryRepo<UserStorageProfile>(ProfileRows, () => ++_nextProfileId);
            if (typeof(T) == typeof(UserJob))
                return (IGenericRepository<T>)(object)new InMemoryRepo<UserJob>(JobRows, () => JobRows.Count + 1);
            throw new NotSupportedException(typeof(T).Name);
        }

        public Task<int> Complete() => Task.FromResult(1);
        public void Detach<T>(T entity) where T : BaseEntity { }
        public Task<bool> CanConnectAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<string> GenerateStateAsync<T>(T data, string keyPrefix, TimeSpan expiry)
        {
            var hash = Guid.NewGuid().ToString("N");
            _states[keyPrefix + hash] = JsonSerializer.Serialize(data);
            return Task.FromResult(hash);
        }

        public Task<T?> ConsumeStateAsync<T>(string stateHash, string keyPrefix)
        {
            if (!_states.Remove(keyPrefix + stateHash, out var json))
                return Task.FromResult<T?>(default);
            return Task.FromResult(JsonSerializer.Deserialize<T>(json));
        }

        public Task<UserOAuthCredential?> GetUserOAuthCredentialByClientId(string clientId, int userId) =>
            Task.FromResult(Credentials.FirstOrDefault(c => c.ClientId == clientId && c.UserId == userId));

        public Task<UserOAuthCredential?> GetUserOAuthCredentialById(int credId, int userId) =>
            Task.FromResult(Credentials.FirstOrDefault(c => c.Id == credId && c.UserId == userId));

        public Task Update(UserOAuthCredential credential) => Task.CompletedTask;
        public Task<UserOAuthCredential> Add(UserOAuthCredential credential) => Task.FromResult(credential);
        public Task<IReadOnlyCollection<UserOAuthCredential>> GetAll(int userId) =>
            Task.FromResult<IReadOnlyCollection<UserOAuthCredential>>(Credentials.Where(c => c.UserId == userId).ToList());

        public Task<TokenResponse> ExchangeCodeForTokensAsync(string code, string clientId, string clientSecret, string redirectUri) =>
            Task.FromResult(new TokenResponse
            {
                AccessToken = "new-access-token",
                RefreshToken = "new-refresh-token",
                ExpiresIn = 3600
            });

        public Task<UserInfoResponse> GetUserInfoAsync(string accessToken) =>
            Task.FromResult(new UserInfoResponse
            {
                Email = "owner@gmail.com",
                VerifiedEmail = true
            });
    }

    private sealed class InMemoryRepo<T>(List<T> items, Func<int> nextId) : IGenericRepository<T> where T : BaseEntity
    {
        public Task<T?> GetByIdAsync(int id) => Task.FromResult(items.FirstOrDefault(i => i.Id == id));
        public Task<IReadOnlyList<T>> ListAllAsync() => Task.FromResult<IReadOnlyList<T>>(items.ToList());

        public Task<IReadOnlyList<T>> ListAsync(
            Expression<Func<T, bool>>? criteria = null,
            Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
            int? skip = null,
            int? take = null,
            params Expression<Func<T, object?>>[] includes)
        {
            var query = items.AsQueryable();
            if (criteria != null) query = query.Where(criteria);
            if (orderBy != null) query = orderBy(query);
            if (skip.HasValue) query = query.Skip(skip.Value);
            if (take.HasValue) query = query.Take(take.Value);
            return Task.FromResult<IReadOnlyList<T>>(query.ToList());
        }

        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> criteria, params Expression<Func<T, object?>>[] includes) =>
            Task.FromResult(items.AsQueryable().FirstOrDefault(criteria));

        public Task<int> CountAsync(Expression<Func<T, bool>> criteria) =>
            Task.FromResult(items.AsQueryable().Count(criteria));

        public void Add(T entity)
        {
            if (entity.Id == 0) entity.Id = nextId();
            items.Add(entity);
        }

        public void Update(T entity) { }
        public void Delete(T entity) => items.Remove(entity);
    }

    private sealed class TestUserAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
