using ModeSync.Domain.Locations;

namespace ModeSync.Tests.Unit.Locations;

public class LocationOwnershipTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Highest_role_wins_and_earliest_join_breaks_ties()
    {
        var lateEditor = Member(LocationRole.Editor, 5);
        var earlyEditor = Member(LocationRole.Editor, 3);
        var earliestMember = Member(LocationRole.Member, 1);

        Assert.Same(earlyEditor, LocationOwnership.NextOwner([earliestMember, lateEditor, earlyEditor]));
        Assert.Same(earliestMember, LocationOwnership.NextOwner([Member(LocationRole.Viewer, 0), earliestMember]));
        Assert.Null(LocationOwnership.NextOwner([]));
    }

    [Fact]
    public void Invite_tokens_have_128_bits_and_hash_ignores_case_and_dashes()
    {
        var token = InviteTokens.New();

        Assert.Matches("^([0-9A-HJKMNP-TV-Z]{4}-){6}[0-9A-HJKMNP-TV-Z]{2}$", token);
        Assert.NotEqual(token, InviteTokens.New());
        Assert.Equal(InviteTokens.Hash(token), InviteTokens.Hash(token.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant()));
    }

    private static LocationMember Member(LocationRole role, int day) => new() { Role = role, JoinedAt = Day.AddDays(day) };
}
