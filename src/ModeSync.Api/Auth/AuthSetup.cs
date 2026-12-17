using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Infrastructure.GeoIp;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Auth;

/// <summary>Секція <c>Auth</c> конфігурації.</summary>
public sealed class AuthOptions
{
    public JwtOptions Jwt { get; set; } = new();

    public GoogleOptions Google { get; set; } = new();
}

public sealed class JwtOptions
{
    /// <summary>HMAC-ключ підпису access-токенів, щонайменше 32 байти. Обов'язковий.</summary>
    public string SigningKey { get; set; } = "";

    public string Issuer { get; set; } = "modesync";

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(60);
}

public sealed class GoogleOptions
{
    /// <summary>OAuth client id веб-, Android- та iOS-клієнтів: допустимі <c>aud</c> Google ID token.</summary>
    public string[] ClientIds { get; set; } = [];
}

public static class AuthSetup
{
    public const string SessionIdClaim = "session_id";

    public const string SystemRoleClaim = "system_role";

    public const string LanguageClaim = "lang";

    /// <summary>Адмін, що переглядає (RFC 8693 <c>act</c>).</summary>
    public const string ActorClaim = "act";

    public const string ImpersonationClaim = "imp";

    public static IServiceCollection AddApiAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
        var key = Encoding.UTF8.GetBytes(options.Jwt.SigningKey);
        if (key.Length < 32)
        {
            throw new InvalidOperationException("Auth:Jwt:SigningKey must be at least 32 bytes.");
        }

        if (!environment.IsDevelopment() && options.Jwt.SigningKey.StartsWith("dev-only", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Auth:Jwt:SigningKey is the development key; set a real secret.");
        }

        services.Configure<AuthOptions>(configuration.GetSection("Auth"));
        services.AddSingleton(new SymmetricSecurityKey(key));
        services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(new ConfigurationManager<OpenIdConnectConfiguration>(
            GoogleIdTokenValidator.MetadataAddress, new OpenIdConnectConfigurationRetriever()));
        services.AddSingleton<GoogleIdTokenValidator>();
        services.AddScoped<TokenIssuer>();
        services.AddScoped<AuthService>();
        services.AddScoped<SecurityJournal>();
        services.AddScoped<ModeSync.Application.IDataExportBuilder, Profile.DataExportBuilder>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = options.Jwt.Issuer,
                ValidAudience = options.Jwt.Issuer,
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.FromSeconds(30),
            };
            jwt.Events = new JwtBearerEvents
            {
                OnTokenValidated = ValidateSessionAsync,
                // EventSource не вміє заголовків: для SSE-потоку токен можна передати в query.
                OnMessageReceived = context =>
                {
                    if (context.Request.Path.Equals(Stream.StreamEndpoints.Path, StringComparison.Ordinal) && context.Request.Query["access_token"] is [{ Length: > 0 } token])
                    {
                        context.Token = token;
                    }

                    return Task.CompletedTask;
                },
            };
        });

        services.AddAuthorization();
        return services;
    }

    /// <summary>Сесія має бути живою на кожному запиті: вихід з пристрою діє одразу, а не коли спливе access-токен.</summary>
    private static async Task ValidateSessionAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var principal = context.Principal!;
        if (principal.FindFirst(ImpersonationClaim) is { } imp)
        {
            await Admin.Impersonation.ValidateAsync(context, Guid.Parse(imp.Value));
            return;
        }

        var sessionId = Guid.Parse(principal.FindFirst(SessionIdClaim)!.Value);
        var db = services.GetRequiredService<ModeSyncDbContext>();
        var session = await db.UserSessions.Where(s => s.Id == sessionId)
            .Select(s => new
            {
                s.RevokedAt,
                s.LastActiveAt,
                s.IpUpdatedAt,
                db.Users.Single(u => u.Id == s.UserId).Language,
                LocationIds = db.LocationMembers.Where(m => m.UserId == s.UserId).Select(m => m.LocationId).ToList(),
            })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        if (session is null || session.RevokedAt is not null)
        {
            context.Fail("Session revoked");
            return;
        }

        // Активність пишемо не частіше разу на хвилину, місце за IP — раз на годину.
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (now - (session.IpUpdatedAt ?? DateTimeOffset.MinValue) > TimeSpan.FromHours(1))
        {
            var ip = SecurityJournal.RequestIp(context.HttpContext);
            var location = services.GetRequiredService<GeoIpLocator>().Locate(ip);
            await db.UserSessions.Where(s => s.Id == sessionId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastActiveAt, now)
                .SetProperty(x => x.Ip, ip)
                .SetProperty(x => x.IpUpdatedAt, now)
                .SetProperty(x => x.IpCountry, location.Country)
                .SetProperty(x => x.IpCity, location.City), context.HttpContext.RequestAborted);
        }
        else if (now - session.LastActiveAt > TimeSpan.FromMinutes(1))
        {
            await db.UserSessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActiveAt, now), context.HttpContext.RequestAborted);
        }

        var currentUser = services.GetRequiredService<CurrentUser>();
        currentUser.UserId = Guid.Parse(principal.FindFirst("sub")!.Value);
        currentUser.SessionId = sessionId;
        // Мова з БД, а не з токена: зміна в профілі діє з наступного запиту.
        currentUser.Language = session.Language;

        // Фільтр локацій пропускає лише дані локацій, де користувач є учасником.
        currentUser.LocationIds = session.LocationIds;
    }
}
