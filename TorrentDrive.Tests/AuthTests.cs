using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TorrentDrive.API.Extensions;
using TorrentDrive.Application.Services;
using TorrentDrive.Application.Services.Setup;
using TorrentDrive.Core.DTOs.Settings;
using TorrentDrive.Core.Entities;
using TorrentDrive.Core.Exceptions;
using TorrentDrive.Core.Interfaces;
using TorrentDrive.Core.Options;
using TorrentDrive.Infrastructure.Services;
using static TorrentDrive.Tests.TestSupport;

namespace TorrentDrive.Tests;

public class AuthTests
{
    private static readonly (string, string?)[] Jwt =
    [
        ("Jwt:Key", "0123456789012345678901234567890123456789"),
        ("Jwt:Issuer", "issuer"),
        ("Jwt:Audience", "audience")
    ];

    private static User Account(int id = 1, string stamp = "current") =>
        new() { Id = id, Email = "owner@example.com", FullName = "Owner", SecurityStamp = stamp };

    [Fact]
    public async Task Accepts_a_token_matching_the_account() =>
        Assert.Equal(HttpStatusCode.OK, await CallWithToken(Account(), stored: Account()));

    [Fact]
    public async Task Rejects_a_valid_token_for_a_user_that_does_not_exist() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await CallWithToken(Account(id: 99), stored: Account()));

    [Fact]
    public async Task Rejects_a_valid_token_with_an_outdated_security_stamp() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await CallWithToken(Account(stamp: "old"), stored: Account()));

    [Fact]
    public async Task Login_is_rate_limited()
    {
        using var app = await StartApp(Account());
        var client = app.GetTestClient();

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/limited")).StatusCode);

        var rejected = await client.GetAsync("/limited");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Contains("RateLimited", await rejected.Content.ReadAsStringAsync());
    }

    private static async Task<HttpStatusCode> CallWithToken(User tokenUser, User stored)
    {
        using var app = await StartApp(stored);
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new TokenService(Config(Jwt)).CreateToken(tokenUser));

        return (await client.GetAsync("/private")).StatusCode;
    }

    private static async Task<WebApplication> StartApp(User stored)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IUserService>(new Users(stored));
        builder.Services.AddIdentityServices(Config(Jwt));
        builder.Services.AddAuthorization();
        builder.Services.AddApiRateLimiting();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapGet("/private", () => Results.Ok()).RequireAuthorization();
        app.MapGet("/limited", () => Results.Ok()).RequireRateLimiting(RateLimitingExtensions.Login);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task Changing_the_password_rotates_the_security_stamp()
    {
        var world = new World();
        world.User.PasswordHash = world.Hasher.Hash("old-password-123");

        await world.Auth().ChangePasswordAsync(1, "old-password-123", "new-password-123");

        Assert.NotEqual("current", world.User.SecurityStamp);
    }

    [Fact]
    public async Task Environment_password_bootstraps_an_instance_with_no_password_yet()
    {
        var world = new World();

        await world.Auth().LoginAsync("owner@example.com", "env-password");

        Assert.True(world.Hasher.Verify(world.User.PasswordHash, "env-password"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Environment_password_stops_working_once_the_instance_is_claimed(bool setupDone, bool anotherHasPassword)
    {
        var world = new World { SetupDone = setupDone, AnotherUserHasPassword = anotherHasPassword };

        await Assert.ThrowsAsync<UnauthorizedException>(() => world.Auth().LoginAsync("owner@example.com", "env-password"));
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            world.Auth().ChangePasswordAsync(1, "env-password", "new-password-123"));
    }

    private sealed class World : IUnitOfWork, ISystemSettingsService, IGenericRepository<User>
    {
        public User User { get; } = Account();
        public IPasswordHasher Hasher { get; } = new PasswordHasherService();
        public bool SetupDone { get; init; }
        public bool AnotherUserHasPassword { get; init; }

        public AuthService Auth() => new(
            Config([.. Jwt, ("ADMIN_EMAIL", "owner@example.com"), ("ADMIN_PASSWORD", "env-password")]),
            new TokenService(Config(Jwt)), new Users(User), Hasher, this, this, NullLogger<AuthService>.Instance);

        public Task<SystemSettings> GetOrCreateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemSettings { SetupCompletedAt = SetupDone ? DateTime.UtcNow : null });

        public Task<User?> FirstOrDefaultAsync(Expression<Func<User, bool>> criteria, params Expression<Func<User, object?>>[] includes)
        {
            var other = new User { Id = 2, PasswordHash = AnotherUserHasPassword ? "hash" : null };
            return Task.FromResult(new[] { User, other }.AsQueryable().FirstOrDefault(criteria));
        }

        public IGenericRepository<T> Repository<T>() where T : BaseEntity => (IGenericRepository<T>)(object)this;

        public Task<int> Complete() => throw new NotSupportedException();
        public void Detach<T>(T entity) where T : BaseEntity => throw new NotSupportedException();
        public Task<bool> CanConnectAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SystemSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SystemSettingsDto> UpdateSettingsAsync(UpdateSystemSettingsRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UploadRoutingOptions> GetRoutingOptionsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public UploadRoutingOptions GetCachedRoutingOptions() => throw new NotSupportedException();
        public Task<User?> GetByIdAsync(int id) => throw new NotSupportedException();
        public Task<IReadOnlyList<User>> ListAllAsync() => throw new NotSupportedException();
        public Task<IReadOnlyList<User>> ListAsync(Expression<Func<User, bool>>? criteria = null,
            Func<IQueryable<User>, IOrderedQueryable<User>>? orderBy = null, int? skip = null, int? take = null,
            params Expression<Func<User, object?>>[] includes) => throw new NotSupportedException();
        public Task<int> CountAsync(Expression<Func<User, bool>> criteria) => throw new NotSupportedException();
        public void Add(User entity) => throw new NotSupportedException();
        public void Update(User entity) => throw new NotSupportedException();
        public void Delete(User entity) => throw new NotSupportedException();
    }

    private sealed class Users(User user) : IUserService
    {
        public Task<User?> GetUserByIdAsync(int userId) => Task.FromResult(userId == user.Id ? user : null);
        public Task<User?> GetUserByEmailAsync(string email) => Task.FromResult<User?>(email == user.Email ? user : null);
        public Task<bool> UserExistsAsync(string email) => Task.FromResult(email == user.Email);
        public Task<User> CreateUser(string email, string name) => throw new NotSupportedException();

        public Task SetPasswordHashAsync(User target, string passwordHash)
        {
            target.PasswordHash = passwordHash;
            return Task.CompletedTask;
        }
    }
}
