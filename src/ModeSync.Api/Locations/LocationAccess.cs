using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Locations;

/// <summary>Перевірка ролі в локації для кожного ендпоінта. Чужа локація — 404, щоб не розкривати, що вона є.</summary>
public static partial class LocationAccess
{
    public static async Task<LocationMember> RequireAsync(
        ModeSyncDbContext db, CurrentUser me, Guid locationId, LocationRole atLeast, CancellationToken ct)
    {
        var member = await db.LocationMembers.Include(m => m.Location)
            .SingleOrDefaultAsync(m => m.LocationId == locationId && m.UserId == me.UserId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "location_not_found");
        return member.Role >= atLeast ? member : throw new AppException(ErrorKind.Forbidden, "location_role_required");
    }

    public static AppException Invalid(string field, string error) =>
        new(ErrorKind.Validation, "validation_failed", errors: new Dictionary<string, string[]> { [field] = [error] });

    /// <summary>Обов'язкова назва: обрізана, не порожня, не довша за <paramref name="max"/>.</summary>
    public static string Name(string? value, int max, string field = "name")
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw Invalid(field, "required");
        }

        return name.Length <= max ? name : throw Invalid(field, $"max_length:{max}");
    }

    /// <summary><c>#RRGGBB</c>; порожній рядок прибирає колір.</summary>
    public static string? Color(string value) =>
        value.Length == 0 ? null : HexColor().IsMatch(value) ? value.ToLowerInvariant() : throw Invalid("color", "hex_rrggbb");

    public static string? Optional(string value, int max, string field) =>
        value.Trim() is var v && v.Length == 0 ? null : v.Length <= max ? v : throw Invalid(field, $"max_length:{max}");

    /// <summary>Код переліку в запиті (<c>ONE_OFF</c>, <c>one_off</c>); невідомий — 422.</summary>
    public static T? Code<T>(string? value, string field)
        where T : struct, Enum =>
        value is null ? null
        : Enum.TryParse<T>(value.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed
        : throw Invalid(field, "unknown_value");

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}
