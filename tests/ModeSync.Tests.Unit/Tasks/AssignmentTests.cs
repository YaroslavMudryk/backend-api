using System.Security.Cryptography;
using ModeSync.Domain.Tasks;

namespace ModeSync.Tests.Unit.Tasks;

public class AssignmentTests
{
    private static readonly Guid[] People = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    [Fact]
    public void Rotation_goes_through_everyone_in_a_circle()
    {
        var seen = new List<Guid>();
        Guid? current = null;
        for (var i = 0; i < 8; i++)
        {
            current = Assignment.NextInRotation(People, current);
            seen.Add(current!.Value);
        }

        Assert.Equal([.. People, .. People], seen);
        Assert.Null(Assignment.NextInRotation([], null));
        Assert.Equal(People[0], Assignment.NextInRotation(People, Guid.NewGuid()));
    }

    [Fact]
    public void Drum_over_10000_spins_is_close_to_uniform_and_never_repeats_twice_in_a_row()
    {
        var counts = People.ToDictionary(p => p, _ => 0);
        Guid? previous = null;
        for (var i = 0; i < 10_000; i++)
        {
            var result = Assignment.Pick(Assignment.DrawCandidates(People, [], previous), RandomNumberGenerator.GetInt32);
            Assert.NotEqual(previous, result);
            counts[result]++;
            previous = result;
        }

        Assert.All(counts.Values, c => Assert.InRange(c, 2_300, 2_700));
    }

    [Fact]
    public void Who_did_the_task_less_often_recently_gets_more_weight()
    {
        var (often, never) = (People[0], People[1]);
        var weights = Assignment.DrawCandidates([often, never], [often, often, often, often, often], previous: null).ToDictionary(c => c.UserId, c => c.Weight);

        Assert.Equal(6, weights[often]);
        Assert.Equal(11, weights[never]);

        // Одна людина — обирається навіть двічі поспіль.
        Assert.Equal(often, Assignment.Pick(Assignment.DrawCandidates([often], [], often), RandomNumberGenerator.GetInt32));
    }
}
