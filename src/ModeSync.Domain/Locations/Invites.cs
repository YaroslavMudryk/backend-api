using System.Security.Cryptography;
using System.Text;

namespace ModeSync.Domain.Locations;

public enum InviteStatus
{
    Pending,
    Accepted,
    Declined,
    Revoked,
    Expired,
}

public enum InviteLinkKind
{
    /// <summary>Лише для наявних акаунтів: нового акаунта посилання не створює.</summary>
    ExistingUsers,

    /// <summary>З реєстрацією через Google, на 1…20 людей.</summary>
    External,
}

public enum InviteLinkUseStatus
{
    Joined,
    PendingApproval,
    Rejected,
}

/// <summary>Персональне запрошення знайденої людини; вона має його прийняти.</summary>
public class LocationInvite : Entity, ILocationScoped
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public Guid LocationId { get; set; }

    public Guid InvitedBy { get; set; }

    public Guid InviteeUserId { get; set; }

    public LocationRole Role { get; set; }

    public InviteStatus Status { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Посилання-запрошення. Сам токен показується один раз, у БД — SHA-256.</summary>
public class LocationInviteLink : Entity, ILocationScoped
{
    public const int MaxExternalUses = 20;
    public const int MaxExistingUsersUses = 50;

    public Guid LocationId { get; set; }

    public Guid CreatedBy { get; set; }

    public InviteLinkKind Kind { get; set; }

    public required string TokenHash { get; set; }

    public LocationRole Role { get; set; }

    /// <summary><c>null</c> — без обмежень (лише для <see cref="InviteLinkKind.ExistingUsers"/>).</summary>
    public int? MaxUses { get; set; }

    public int UsesCount { get; set; }

    public bool RequiresApproval { get; set; }

    /// <summary>Підказка для автора («Бабуся й дідусь»).</summary>
    public string? Note { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now && (MaxUses is null || UsesCount < MaxUses);
}

/// <summary>Хто й коли скористався посиланням; з ручним підтвердженням — заявка на приєднання.</summary>
public class LocationInviteLinkUse : Entity, ILocationScoped
{
    public Guid LocationId { get; set; }

    public Guid LinkId { get; set; }

    public LocationInviteLink Link { get; set; } = null!;

    public Guid UserId { get; set; }

    public bool IsNewAccount { get; set; }

    public InviteLinkUseStatus Status { get; set; }

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
}

public static class InviteTokens
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>128 біт випадковості в Crockford Base32 групами по 4: <c>R4M8-T2PA-…</c>.</summary>
    public static string New()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        var bits = new System.Numerics.BigInteger(bytes, isUnsigned: true);
        var chars = new StringBuilder();
        for (var i = 0; i < 26; i++)
        {
            chars.Append(Alphabet[(int)(bits % 32)]);
            bits /= 32;
        }

        return string.Join('-', Enumerable.Range(0, 7).Select(i => chars.ToString(i * 4, Math.Min(4, 26 - (i * 4)))));
    }

    /// <summary>Хеш нормалізованого токена: регістр і дефіси не мають значення.</summary>
    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token.Replace("-", "", StringComparison.Ordinal).Trim().ToUpperInvariant())));
}

public static class LocationOwnership
{
    /// <summary>
    /// Кому перейде власність, коли власника не стане: найвища роль, за рівності — хто раніше приєднався.
    /// <c>null</c> — інших учасників немає.
    /// </summary>
    public static LocationMember? NextOwner(IEnumerable<LocationMember> others) =>
        others.OrderByDescending(m => m.Role).ThenBy(m => m.JoinedAt).FirstOrDefault();
}
