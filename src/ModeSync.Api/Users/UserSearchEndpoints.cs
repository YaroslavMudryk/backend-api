using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Users;

/// <param name="EmailMasked">Пошта частково прихована: <c>m…a@gmail.com</c>.</param>
/// <param name="IsMember">Уже в локації <c>location_id</c> із запиту.</param>
public sealed record UserSearchResult(Guid Id, string? DisplayName, string? Username, string? AvatarUrl, string EmailMasked, bool IsMember);

public static class UserSearchEndpoints
{
    public const int MaxResults = 10;

    public static void MapUserSearchEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/users/search", Search).WithTags("Users").RequireRateLimiting("user_search");

    /// <summary>
    /// Пошук для запрошення: <c>@username</c> чи просто username — за префіксом від 3 символів і лише серед тих, хто це дозволив;
    /// рядок з <c>@</c> посередині — точний email, знаходить усіх.
    /// </summary>
    private static async Task<List<UserSearchResult>> Search(string? q, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "location_id")] Guid? locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var query = q?.Trim().ToLowerInvariant() ?? "";
        var users = db.Users.Where(u => u.Id != me.UserId);
        if (query.IndexOf('@') > 0)
        {
            users = users.Where(u => u.Email == query);
        }
        else
        {
            var prefix = query.TrimStart('@');
            if (prefix.Length < 3)
            {
                throw new AppException(ErrorKind.Validation, "validation_failed", errors: new Dictionary<string, string[]> { ["q"] = ["min_length:3"] });
            }

            users = users.Where(u => u.DiscoverableByUsername && u.Username != null && u.Username.StartsWith(prefix));
        }

        var found = await users.OrderBy(u => u.Username).Take(MaxResults)
            .Select(u => new
            {
                u.Id,
                u.DisplayName,
                u.Username,
                u.AvatarUrl,
                u.Email,
                IsMember = locationId != null && db.LocationMembers.Any(m => m.LocationId == locationId && m.UserId == u.Id),
            })
            .ToListAsync(ct);
        return found.Select(u => new UserSearchResult(u.Id, u.DisplayName, u.Username, u.AvatarUrl, MaskEmail(u.Email), u.IsMember)).ToList();
    }

    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0)
        {
            return "…";
        }

        var local = email[..at];
        return (local.Length > 2 ? $"{local[0]}…{local[^1]}" : $"{local[0]}…") + email[at..];
    }
}
