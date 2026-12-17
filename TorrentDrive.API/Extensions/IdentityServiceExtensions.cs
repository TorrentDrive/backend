using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using TorrentDrive.Core.Interfaces;

namespace TorrentDrive.API.Extensions
{
    public static class IdentityServiceExtensions
    {
        public static IServiceCollection AddIdentityServices(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configuration["Jwt:Key"] ?? string.Empty)),
                        ValidateIssuer = true,
                        ValidIssuer = configuration["Jwt:Issuer"],
                        ValidateAudience = true,
                        ValidAudience = configuration["Jwt:Audience"]
                    };
                    options.Events = new JwtBearerEvents { OnTokenValidated = ValidateSessionAsync };
                });

            return services;
        }

        /// <summary>
        /// A signature proves the token was issued here, not that the account still exists
        /// or that its password is unchanged.
        /// </summary>
        private static async Task ValidateSessionAsync(TokenValidatedContext context)
        {
            var principal = context.Principal;

            if (!int.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                context.Fail("Token has no user id.");
                return;
            }

            var users = context.HttpContext.RequestServices.GetRequiredService<IUserService>();
            var user = await users.GetUserByIdAsync(userId);

            if (user == null || principal!.FindFirstValue(ITokenService.SecurityStampClaim) != user.SecurityStamp)
                context.Fail("Session is no longer valid.");
        }
    }
}