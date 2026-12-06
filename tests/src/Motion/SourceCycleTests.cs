using AlleyCat.Motion;
using Godot;
using Xunit;

namespace AlleyCat.Tests.Motion;

/// <summary>ANIM-002 TR4 raw repetition: per-sample wrap identity, SE2 accumulation and elapsed phase.</summary>
public sealed class SourceCycleTests
{
    /// <summary>Each sample of a window crossing the cycle end maps to its original frame and cycle count.</summary>
    [Fact]
    public void Locate_WrapsEachSampleSeparately()
    {
        Assert.Equal([38, 0, 1, 2], Enumerable.Range(38, 4).Select(i => SourceCycle.Locate(0, 39, i).OriginalFrame));
        Assert.Equal([0, 1, 1, 1], Enumerable.Range(38, 4).Select(i => SourceCycle.Locate(0, 39, i).CycleIndex));
        Assert.Equal([0, 1, 1, 2], Enumerable.Range(1, 4).Select(i => SourceCycle.Locate(0, 2, i).CycleIndex));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => SourceCycle.Locate(0, 0, 1));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => SourceCycle.Locate(5, 10, 4));
    }

    /// <summary>Travel composes as a group power: a quarter turn with forward travel returns to the origin in four cycles.</summary>
    [Fact]
    public void AccumulatedTravel_RotatesTranslationOnSubsequentCycles()
    {
        var travel = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), new Vector3(1, 0, 0));
        Assert.Equal(Transform3D.Identity, SourceCycle.AccumulatedTravel(travel, 0));
        Transform3D two = SourceCycle.AccumulatedTravel(travel, 2);
        Assert.InRange(two.Origin.DistanceTo(new Vector3(1, 0, -1)), 0, 1e-6f);
        Assert.InRange(SourceCycle.AccumulatedTravel(travel, 4).Origin.Length(), 0, 1e-6f);
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => SourceCycle.AccumulatedTravel(travel, -1));
    }

    /// <summary>The elapsed clock keeps intended time across cycles and freezes abandoned phase on stop.</summary>
    [Fact]
    public void PhaseClock_KeepsElapsedTimeAcrossCyclesAndFreezesOnStop()
    {
        var clock = new SourcePhaseClock();
        clock.Activate("raw-trial", 0, 38, 0, 39);
        SourcePhaseClock.Selection first = clock.Select(0, 49.0 / 30);
        SourcePhaseClock.Selection later = clock.Select(3.9, 49.0 / 30);
        Assert.Equal(3, later.CycleIndex);
        Assert.Equal(117, later.SourceFrame, 8);
        Assert.Equal(0, later.InCycleFrame, 8);
        Assert.True(later.Available);
        Assert.True(clock.IsCurrent(first));
        clock.Stop(4);
        Assert.False(clock.IsCurrent(first));
        Assert.Equal(clock.Select(4, 0).SourceFrame, clock.Select(20, 0).SourceFrame);
        Assert.False(clock.Select(20, 0).Available);
    }
}
