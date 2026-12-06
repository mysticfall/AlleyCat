using AlleyCat.Control;
using AlleyCat.Motion;
using AlleyCat.Tests.Motion;
using Xunit;

namespace AlleyCat.Tests.Control;

/// <summary>Normal source-landmark policy; synthetic root endpoints, never generated-motion acceptance.</summary>
public sealed class MetadataStationaryTurnTests
{
    /// <summary>Two primary source lifts per cycle; intensity changes only the next cycle's angular allocation.</summary>
    [Theory]
    [InlineData("left_turn")]
    [InlineData("right_turn")]
    public void MappedLifts_UseMeasuredAnglesAndLatchMagnitude(string role)
    {
        int first = SyntheticTurn.Feet[0].Lift, second = SyntheticTurn.Feet[1].Lift;
        double span = SyntheticTurn.Progress(role, SyntheticTurn.Period);
        var turn = new MetadataStationaryTurn(SyntheticTurn.Reference(role), .17);
        MetadataStationaryTurn.Snapshot a = turn.Select(1);
        Assert.Equal(first, a.WindowStart);
        Assert.InRange(Math.Abs(a.RootYaw - .17 - (Math.Tau / 3 * SyntheticTurn.Progress(role, first) / Math.Abs(span))), 0, 1e-5);
        Assert.True(turn.Complete(a));
        MetadataStationaryTurn.Snapshot b = turn.Select(.4);
        Assert.Equal(second, b.WindowStart);
        Assert.Equal(1, b.Magnitude);
        Assert.InRange(Math.Abs(b.RootYaw - .17 - (Math.Tau / 3 * SyntheticTurn.Progress(role, second) / Math.Abs(span))), 0, 1e-5);
        Assert.False(turn.Complete(a));
        Assert.True(turn.Complete(b));
        MetadataStationaryTurn.Snapshot c = turn.Select(.4);
        Assert.Equal(first + SyntheticTurn.Period, c.WindowStart);
        Assert.Equal(Math.Sign(span) * 48, c.Allocation * 180 / Math.PI, 8);
        Assert.Equal(Math.Sign(span) * 120, (c.CycleStart - .17) * 180 / Math.PI, 8);
        turn.Retire();
        Assert.Null(turn.Owner);
        Assert.False(turn.Complete(c));
    }

    /// <summary>The turn record must agree with the episode it is bound to before any worker uses it.</summary>
    [Fact]
    public void TurnReference_RejectsRecordsThatDisagreeWithTheEpisode()
    {
        _ = SyntheticTurn.Reference("left_turn");
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => r["duration_seconds"] = 2.5));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => r["angular_rate_radians_per_second"] = 1.0));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => r["signed_span_radians"] = .9));
        _ = Assert.Throws<InvalidDataException>(() => new StationaryTurnReference("right_turn",
            SyntheticTurn.Headings("left_turn"), SyntheticTurn.Record("left_turn"), SyntheticTurn.RangeStart));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => Foot(r, 0)["lift"] = SyntheticTurn.Landmark("left_turn", 1, .5)));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => Foot(r, 1)["recovery"] = SyntheticTurn.Landmark("left_turn", 60)));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => Foot(r, 1)["recovery"] = SyntheticTurn.Landmark("left_turn", 10)));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => Foot(r, 1)["foot"] = "LeftFoot"));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => r["conventions"] = new Dictionary<string, object?>
        {
            ["facing"] = "Hips Basis.Z",
            ["sign"] = StationaryTurnReference.SignConvention,
            ["lift_measurement"] = "joint origin"
        }.AsReadOnly()));
        _ = Assert.Throws<InvalidDataException>(() => SyntheticTurn.Reference("left_turn", r => r["feet"] = new List<object?>().AsReadOnly()));
    }

    private static Dictionary<string, object?> Foot(Dictionary<string, object?> record, int index)
    {
        List<object?> feet = [.. (IReadOnlyList<object?>)record["feet"]!];
        var foot = new Dictionary<string, object?>((IReadOnlyDictionary<string, object?>)feet[index]!);
        feet[index] = foot;
        record["feet"] = feet;
        return foot;
    }
}
