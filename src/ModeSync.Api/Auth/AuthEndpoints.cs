namespace ModeSync.Api.Auth;

public sealed record GoogleSignInRequest(string? IdToken);

public sealed record RefreshRequest(string? RefreshToken);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this RouteGroupBuilder app)
    {
        var auth = app.MapGroup("/auth").WithTags("Auth");
        auth.MapPost("/google", (GoogleSignInRequest request, AuthService service, CancellationToken ct) =>
                service.SignInWithGoogleAsync(request.IdToken, ct))
            .AllowAnonymous()
            .RequireRateLimiting("login");
        auth.MapPost("/refresh", (RefreshRequest request, AuthService service, CancellationToken ct) =>
                service.RefreshAsync(request.RefreshToken, ct))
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
