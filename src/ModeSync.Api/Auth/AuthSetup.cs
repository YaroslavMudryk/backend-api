using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModeSync.Application;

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
                // ponytail: відкликану сесію access-токен ще пропускає до 15 хв; перевірку сесії додає задача 1.7 (блокування).
                OnTokenValidated = context =>
                {
                    var principal = context.Principal!;
                    var currentUser = context.HttpContext.RequestServices.GetRequiredService<CurrentUser>();
                    currentUser.UserId = Guid.Parse(principal.FindFirst("sub")!.Value);
                    currentUser.SessionId = Guid.Parse(principal.FindFirst(SessionIdClaim)!.Value);
                    currentUser.Language = principal.FindFirst(LanguageClaim)?.Value;
                    return Task.CompletedTask;
                },
            };
        });

        services.AddAuthorization();
        return services;
    }
}
