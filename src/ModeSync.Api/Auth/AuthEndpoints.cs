using ModeSync.Api.Sessions;

namespace ModeSync.Api.Auth;

/// <param name="IdToken">Google ID token з Google Sign-In.</param>
/// <param name="Device">Лише з мобільного застосунку; веб визначається за заголовками браузера.</param>
public sealed record GoogleSignInRequest(string? IdToken, DeviceRequest? Device = null);

public sealed record RefreshRequest(string? RefreshToken);

/// <summary>Лише Development з <c>DevSignIn:Enabled</c>.</summary>
public sealed record DevSignInRequest(string? Email, DeviceRequest? Device = null);

/// <param name="Token">Токен з посилання відновлення від адміна.</param>
/// <param name="IdToken">Google ID token акаунта, який треба прив'язати.</param>
public sealed record RecoverRequest(string? Token, string? IdToken, DeviceRequest? Device = null);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this RouteGroupBuilder app)
    {
        var auth = app.MapGroup("/auth").WithTags("Auth");
        auth.MapPost("/google", (GoogleSignInRequest request, AuthService service, CancellationToken ct) =>
                service.SignInWithGoogleAsync(request.IdToken, request.Device, ct))
            .AllowAnonymous()
            .RequireRateLimiting("login");
        auth.MapPost("/refresh", (RefreshRequest request, AuthService service, CancellationToken ct) =>
                service.RefreshAsync(request.RefreshToken, ct))
            .AllowAnonymous()
            .RequireRateLimiting("login");
        auth.MapPost("/recover", (RecoverRequest request, AuthService service, CancellationToken ct) =>
                service.RecoverAsync(request.Token, request.IdToken, request.Device, ct))
            .AllowAnonymous()
            .RequireRateLimiting("login");
        auth.MapPost("/logout", async (AuthService service, CancellationToken ct) =>
        {
            await service.LogoutAsync(ct);
            return Results.NoContent();
        });

        var me = app.MapGroup("/me").WithTags("Account");
        me.MapGet("/identities", (AuthService service, CancellationToken ct) => service.IdentitiesAsync(ct));
        me.MapDelete("/identities/{id:guid}", async (Guid id, AuthService service, CancellationToken ct) =>
        {
            await service.UnlinkIdentityAsync(id, ct);
            return Results.NoContent();
        });
    }
}
