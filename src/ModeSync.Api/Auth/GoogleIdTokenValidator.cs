using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModeSync.Application;

namespace ModeSync.Api.Auth;

public sealed record GoogleAccount(string Subject, string Email, string? Name, string? Picture);

/// <summary>
/// Перевіряє Google ID token: підпис ключами Google (кешуються й оновлюються самі), <c>iss</c>, <c>aud</c>
/// (один з наших client id), <c>exp</c> і <c>email_verified</c>.
/// </summary>
public sealed class GoogleIdTokenValidator(IConfigurationManager<OpenIdConnectConfiguration> google, IOptions<AuthOptions> options)
{
    public const string MetadataAddress = "https://accounts.google.com/.well-known/openid-configuration";

    private static readonly string[] Issuers = ["https://accounts.google.com", "accounts.google.com"];

    private readonly JsonWebTokenHandler handler = new();

    public async Task<GoogleAccount> ValidateAsync(string? idToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idToken))
        {
            throw Invalid();
        }

        var configuration = await google.GetConfigurationAsync(ct);
        var result = await handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuers = Issuers,
            ValidAudiences = options.Value.Google.ClientIds,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromMinutes(1),
        });

        if (!result.IsValid
            || Claim(result, "sub") is not string subject
            || Claim(result, "email") is not string email
            || !IsTrue(Claim(result, "email_verified")))
        {
            throw Invalid();
        }

        return new GoogleAccount(subject, email.ToLowerInvariant(), Claim(result, "name") as string, Claim(result, "picture") as string);
    }

    private static object? Claim(TokenValidationResult result, string name) =>
        result.Claims.TryGetValue(name, out var value) ? value : null;

    private static bool IsTrue(object? value) => value is true || (value is string s && bool.TryParse(s, out var b) && b);

    private static AppException Invalid() => new(ErrorKind.Unauthorized, "invalid_google_token");
}
