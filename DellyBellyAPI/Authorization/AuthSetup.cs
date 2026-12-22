using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace DellyBelly.API.Authorization;

public static class AuthSetup
{
    public static void Register(WebApplicationBuilder builder)
    {
        var jwtSecret = builder.Configuration["Jwt:Secret"]
            ?? throw new InvalidOperationException("Jwt:Secret is not configured.");

        builder.Services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme    = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.Events = new JwtBearerEvents { OnTokenValidated = Access.ValidateIdentity };
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer           = true,
                ValidateAudience         = true,
                ValidateLifetime         = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer              = builder.Configuration["Jwt:Issuer"],
                ValidAudience            = builder.Configuration["Jwt:Audience"],
                IssuerSigningKey         = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                ClockSkew                = TimeSpan.Zero,
            };
        });

        builder.Services.AddAuthorization(Access.Configure);
        builder.Services.AddSingleton(new PermissionMode(builder.Configuration.GetValue<bool>("Permissions:Enabled")));
        builder.Services.AddScoped<IGrantStore, SqlGrantStore>();
        builder.Services.AddScoped<PermissionManager>();
        builder.Services.AddSingleton<PermissionChanges>();
        builder.Services.AddSingleton<MailboxChallenges>();
        builder.Services.AddSingleton<IGoogleIdentity, GoogleIdentityVerifier>();
        builder.Services.AddRateLimiter(options =>
        {
            options.AddPolicy("verification", context =>
                System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Clamp(builder.Configuration.GetValue("Limits:VerificationIpPerMinute", 12), 1, 120), Window = TimeSpan.FromMinutes(1)
                    }));
        });
    }
}
