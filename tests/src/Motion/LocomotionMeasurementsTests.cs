using AlleyCat.Motion;
using Godot;
using Xunit;

namespace AlleyCat.Tests.Motion;

/// <summary>ANIM-002 TR1–TR2: measurement records attached to project takes parse exactly, and malformed records fail.</summary>
public sealed class LocomotionMeasurementsTests
{
    /// <summary>A gait cycle record yields its period, start-frame travel, facing and physical speed.</summary>
    [Fact]
    public void GaitCycle_ParsesTheProjectRecord()
    {
        GaitCycleMeasurement cycle = LocomotionMeasurements.ParseGaitCycle(Gait());
        Assert.Equal(36, cycle.Period);
        Assert.Equal(new Vector3(-0.0138f, 0.0097f, 0.6795f), cycle.Travel);
        Assert.Equal(-0.004254, cycle.FacingRadians);
        Assert.Equal(0.56639, cycle.Speed);
        Assert.Equal(new Vector3(-0.0203f, 0, 0.9998f), cycle.Direction);
    }

    /// <summary>Unknown, missing or invalid fields are rejected rather than ignored.</summary>
    [Theory]
    [InlineData("extra", 1.0)]
    [InlineData("period", 0L)]
    [InlineData("period", 36.5)]
    [InlineData("speed", -1.0)]
    [InlineData("facing_radians", double.NaN)]
    public void GaitCycle_RejectsMalformedRecords(string field, object value)
    {
        Dictionary<string, object?> record = Gait();
        record[field] = value;
        _ = Assert.Throws<InvalidDataException>(() => LocomotionMeasurements.ParseGaitCycle(record.AsReadOnly()));
        _ = record.Remove(field == "extra" ? "travel" : field);
        _ = Assert.Throws<InvalidDataException>(() => LocomotionMeasurements.ParseGaitCycle(record.AsReadOnly()));
    }

    /// <summary>An idle loop record carries no fields.</summary>
    [Fact]
    public void IdleLoop_AcceptsOnlyAnEmptyRecord()
    {
        LocomotionMeasurements.CheckIdleLoop(new Dictionary<string, object?>().AsReadOnly());
        _ = Assert.Throws<InvalidDataException>(() => LocomotionMeasurements.CheckIdleLoop(
            new Dictionary<string, object?> { ["period"] = 30L }.AsReadOnly()));
    }

    private static Dictionary<string, object?> Gait() => new()
    {
        ["period"] = 36L,
        ["travel"] = new List<object?> { -0.0138, 0.0097, 0.6795 }.AsReadOnly(),
        ["facing_radians"] = -0.004254,
        ["speed"] = 0.56639,
        ["direction"] = new List<object?> { -0.0203, 0.0, 0.9998 }.AsReadOnly()
    };
}
