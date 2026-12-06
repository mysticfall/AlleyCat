using AlleyCat.Motion;

namespace AlleyCat.Tests.Motion;

/// <summary>
/// An analytic stationary-turn episode for turn-mapping tests: facing follows a smoothstep over a 60-frame episode,
/// starting near +π so that raw headings wrap. Expected angles come from the curve, not from the code under test.
/// </summary>
internal static class SyntheticTurn
{
    public const int Period = 60;
    public const double Span = 1.2;
    public const int RangeStart = 15;
    public const double StartHeading = 3.0;

    /// <summary>Lift, toe and recovery landmark frames local to the episode.</summary>
    public static readonly (string Foot, int Lift, int Toe, int Recovery)[] Feet =
        [("LeftFoot", 1, 0, 5), ("RightFoot", 15, 18, 55)];

    /// <summary>Signed facing progress from the episode start at a local frame.</summary>
    public static double Progress(string role, double frame)
    {
        double x = frame / Period;
        return Sign(role) * Span * x * x * (3 - (2 * x));
    }

    public static int Sign(string role) => role == "left_turn" ? 1 : -1;

    /// <summary>Raw facing per episode frame, wrapped into (-π, π].</summary>
    public static double[] Headings(string role)
        => [.. Enumerable.Range(0, Period + 1).Select(frame => Math.IEEERemainder(StartHeading + Progress(role, frame), Math.Tau))];

    /// <summary>The turn record of the episode, optionally edited before parsing.</summary>
    public static TurnMeasurement Record(string role, Action<Dictionary<string, object?>>? change = null)
    {
        double duration = Period / 30.0;
        double span = Progress(role, Period);
        var record = new Dictionary<string, object?>
        {
            ["signed_span_radians"] = span,
            ["duration_seconds"] = duration,
            ["angular_rate_radians_per_second"] = span / duration,
            ["feet"] = Feet.Select(foot => (object?)new Dictionary<string, object?>
            {
                ["foot"] = foot.Foot,
                ["lift"] = Landmark(role, foot.Lift),
                ["toe"] = Landmark(role, foot.Toe),
                ["recovery"] = Landmark(role, foot.Recovery)
            }.AsReadOnly()).ToList().AsReadOnly(),
            ["conventions"] = new Dictionary<string, object?>
            {
                ["facing"] = StationaryTurnReference.FacingConvention,
                ["sign"] = StationaryTurnReference.SignConvention,
                ["lift_measurement"] = "Foot and toe height is the canonical joint origin +Y, including the source root."
            }.AsReadOnly()
        };
        change?.Invoke(record);
        return LocomotionMeasurements.ParseTurnReference(record.AsReadOnly());
    }

    /// <summary>The bound turn reference of the episode.</summary>
    public static StationaryTurnReference Reference(string role, Action<Dictionary<string, object?>>? change = null)
        => new(role, Headings(role), Record(role, change), RangeStart);

    /// <summary>A landmark record at a local frame, editable through its dictionary.</summary>
    public static IReadOnlyDictionary<string, object?> Landmark(string role, int frame, double? progress = null)
        => new Dictionary<string, object?>
        {
            ["frame"] = (long)(frame + RangeStart),
            ["phase"] = frame / (double)Period,
            ["progress_radians"] = progress ?? Progress(role, frame)
        }.AsReadOnly();
}
