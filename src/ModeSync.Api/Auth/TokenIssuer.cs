using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Auth;

public sealed record TokenPair(string AccessToken, string RefreshToken, int ExpiresIn, string TokenType = "Bearer");

/// <summary>Видає access-токен (JWT, 15 хв) і новий refresh-токен сесії (60 днів, у БД лише хеш).</summary>
public sealed class TokenIssuer(ModeSyncDbContext db, SymmetricSecurityKey key, IOptions<AuthOptions> options, TimeProvider time)
{
    private static readonly JsonWebTokenHandler Handler = new();

    /// <summary>Додає refresh-токен у контекст; зберігає його виклик <c>SaveChanges</c> разом з рештою змін.</summary>
    public TokenPair Issue(User user, UserSession session)
    {
        var jwt = options.Value.Jwt;
        var now = time.GetUtcNow();

        var accessToken = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Issuer,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.Add(jwt.AccessTokenLifetime).UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = user.Id.ToString(),
                [AuthSetup.SessionIdClaim] = session.Id.ToString(),
                [AuthSetup.SystemRoleClaim] = user.SystemRole == SystemRole.Admin ? "ADMIN" : "USER",
                [AuthSetup.LanguageClaim] = user.Language,
            },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });

        var refreshToken = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        db.RefreshTokens.Add(new RefreshToken
        {
            SessionId = session.Id,
            TokenHash = Hash(refreshToken),
            CreatedAt = now,
            ExpiresAt = now.Add(jwt.RefreshTokenLifetime),
        });

        return new TokenPair(accessToken, refreshToken, (int)jwt.AccessTokenLifetime.TotalSeconds);
    }

    /// <summary>SHA-256: токен — 256 випадкових біт, тож повільний хеш не потрібен.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
