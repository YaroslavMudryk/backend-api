using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

/// <summary>
/// Політика <c>AdminOnly</c> для всіх <c>/admin/*</c>. Роль читається з БД, а не з токена:
/// знятий адмін втрачає доступ одразу, а не через 15 хв, коли сплине access-токен.
/// </summary>
public static class AdminAccess
{
    public const string Policy = "AdminOnly";

    public static IServiceCollection AddAdminAccess(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, AdminHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(Policy, policy => policy.RequireAuthenticatedUser().AddRequirements(new AdminRequirement()));
        return services;
    }

    private sealed class AdminRequirement : IAuthorizationRequirement;

    private sealed class AdminHandler(ModeSyncDbContext db, CurrentUser currentUser) : AuthorizationHandler<AdminRequirement>
    {
        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
        {
            if (currentUser.UserId is { } id && currentUser.ImpersonationId is null && await db.Users.AnyAsync(u => u.Id == id && u.SystemRole == SystemRole.Admin))
            {
                context.Succeed(requirement);
            }
        }
    }
}
