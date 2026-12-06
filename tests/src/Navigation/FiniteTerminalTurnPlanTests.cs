using AlleyCat.Navigation;
using AlleyCat.Tests.Motion;
using Xunit;

namespace AlleyCat.Tests.Navigation;

/// <summary>Approved finite allocation mathematics, not generated gait quality.</summary>
public sealed class FiniteTerminalTurnPlanTests
{
    /// <summary>Source angles, rather than time fractions, determine both signed primary cue maps.</summary>
    [Theory]
    [InlineData("left_turn")]
    [InlineData("right_turn")]
    public void HalfTurnsUse120Then60AndPrimarySourceAnglesInBothDirections(string role)
    {
        int sign = SyntheticTurn.Sign(role);
        var plan = new FiniteTerminalTurnPlan(SyntheticTurn.Reference(role), .3, sign * Math.PI);
        Assert.Equal(2, plan.Allocations.Count);
        Assert.Equal(sign * 120, plan.Allocations[0] * 180 / Math.PI, 8);
        Assert.Equal(sign * 60, plan.Allocations[1] * 180 / Math.PI, 8);
        int a = SyntheticTurn.Feet[0].Lift, b = SyntheticTurn.Feet[1].Lift;
        Assert.Equal([a, b, a, b], plan.Cues.Select(c => c.Frame));
        double span = SyntheticTurn.Progress(role, SyntheticTurn.Period);
        foreach (FiniteTerminalTurnPlan.Cue cue in plan.Cues)
        {
            double allocation = sign * (cue.Cycle == 0 ? 120 : 60) * Math.PI / 180;
            double expected = .3 + (cue.Cycle == 0 ? 0 : sign * 120 * Math.PI / 180)
                + (allocation * SyntheticTurn.Progress(role, cue.Frame) / span);
            Assert.Equal(expected, cue.MappedWorldYaw, 6);
            Assert.Equal(cue.Frame + (cue.Cycle * SyntheticTurn.Period), cue.VirtualFrame);
            Assert.False(plan.FinishedCues);
            plan.Service();
        }

        Assert.True(plan.FinishedCues);
        var small = new FiniteTerminalTurnPlan(SyntheticTurn.Reference(role), .3, sign * .1);
        _ = Assert.Single(small.Allocations);
        Assert.Equal(2, small.Cues.Count);
    }
}
