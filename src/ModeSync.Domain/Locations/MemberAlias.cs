namespace ModeSync.Domain.Locations;

/// <summary>Особисте псевдо учасника: бачить лише автор. <c>LocationId = null</c> — у всіх спільних локаціях.</summary>
public class MemberAlias : Entity
{
    public const int MaxLength = 40;

    public Guid OwnerUserId { get; set; }

    public Guid TargetUserId { get; set; }

    public Guid? LocationId { get; set; }

    public required string Alias { get; set; }
}
