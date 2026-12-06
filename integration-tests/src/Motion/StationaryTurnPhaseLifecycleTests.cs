using AlleyCat.Motion;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

/// <summary>Shared intended phase and raw pose continuity; no native output or foot-naturalness acceptance.</summary>
public sealed class StationaryTurnPhaseLifecycleTests
{
    /// <summary>Aligned activation occurs once; wraps keep raw articulation/SE2, interruption reinitialises, travel stays unchanged.</summary>
    [Headless]
    [Fact]
    public void AngularEntry_ContinuesThroughWrapReactivationAndTravelWithoutPlacementJump()
    {
        const double horizon = 49.0 / 30;
        SomaMotionData data = ProjectLocomotionFixture.Calibration();
        LocomotionRoleSampler sampler = ProjectLocomotionFixture.Sampler(data);
        SomaTake take = ProjectLocomotionFixture.Take(data, "left_turn");
        int period = take.FrameCount - 1;
        // Entry aligns the first future window with an episode start: intended phase is the complement of the horizon.
        int offset = (period - (49 % period)) % period;
        int aligned = offset + 49;
        Assert.Equal(0, aligned % period);
        Basis facing = new(Vector3.Up, .4f);
        Vector3 ground = new(3, 0, 5);
        Assert.True(sampler.SetIntent("left_turn", 0, horizon));
        Transform3D[][] first = sampler.Targets(0, horizon, facing, ground);
        long revision = sampler.Selection.Revision;
        Assert.Equal(offset, sampler.Selection.SourceFrame, 8);
        Assert.Equal(aligned, sampler.Selection.WindowStart);
        Assert.False(sampler.SetIntent("left_turn", 1, 34.0 / 30)); // Same role, changed request/horizon: no rearming.
        _ = sampler.Targets(1, horizon, facing, ground);
        Assert.Equal(offset + 30, sampler.Selection.SourceFrame, 8);
        Assert.Equal(aligned + 30, sampler.Selection.WindowStart);
        Assert.Equal(revision, sampler.Selection.Revision);

        // A window straddling the episode end keeps each original frame's articulation unchanged.
        int straddle = aligned + period - 2;
        Transform3D[][] wrapped = sampler.Targets((straddle - aligned) / 30.0, horizon, facing, ground);
        Assert.Equal(straddle, sampler.Selection.WindowStart);
        int[] frames = [.. Enumerable.Range(straddle, 4).Select(f => SourceCycle.Locate(0, period, f).OriginalFrame)];
        Assert.Equal([period - 2, period - 1, 0, 1], frames);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(take.Frame(frames[i])[1..].ToArray(), wrapped[i][1..]);
            Assert.Equal(take.Frame(frames[i])[0].Origin.Y, wrapped[i][0].Origin.Y, 5);
        }
        Transform3D[][] nextCycle = sampler.Targets(period / 30.0, horizon, facing, ground);
        Assert.Equal(aligned + period, sampler.Selection.WindowStart);
        for (int i = 0; i < 4; i++)
        {
            // The accumulated episode yaw/drift is not an extra actor-root placement on first or later wraps.
            Assert.True(first[i][0].IsEqualApprox(nextCycle[i][0]));
            Assert.Equal(first[i][1..], nextCycle[i][1..]);
        }
        Assert.Equal(new Vector2(3, 5), new Vector2(first[0][0].Origin.X, first[0][0].Origin.Z));
        double now = period / 30.0;
        _ = sampler.SetIntent("", now);
        Assert.False(sampler.Selection.Available);
        _ = Assert.Throws<InvalidOperationException>(() => sampler.Targets(now, horizon, facing, ground));
        _ = sampler.SetIntent("left_turn", now + 1, horizon);
        _ = sampler.Targets(now + 1, horizon, facing, ground);
        Assert.Equal(aligned, sampler.Selection.WindowStart);
        Assert.True(sampler.Selection.Revision > revision);
        int rightPeriod = ProjectLocomotionFixture.Take(data, "right_turn").FrameCount - 1;
        _ = sampler.SetIntent("right_turn", now + 2, horizon);
        _ = sampler.Targets(now + 2, horizon, facing, ground);
        Assert.Equal(0, sampler.Selection.WindowStart % rightPeriod);
        _ = sampler.SetIntent("forward", now + 3, horizon);
        Transform3D[][] travel = sampler.Targets(now + 3, horizon, facing, ground);
        Assert.Equal(0, sampler.Selection.SourceFrame, 8);
        Assert.Equal(49, sampler.Selection.WindowStart);
        LocomotionRoleSampler unchangedTravel = ProjectLocomotionFixture.Sampler(data);
        _ = unchangedTravel.SetIntent("forward", now + 3);
        Transform3D[][] expectedTravel = unchangedTravel.Targets(now + 3, horizon, facing, ground);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(expectedTravel[i], travel[i]);
        }
    }
}
