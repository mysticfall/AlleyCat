using Godot;

namespace AlleyCat.Motion;

/// <summary>
/// A locomotion gait role's approved cycle (TOOL-ANIM project format): one complete cycle whose period equals the
/// half-open range length, with the travel and facing change from its start frame to the excluded end frame.
/// </summary>
/// <param name="Period">Cycle length in frames.</param>
/// <param name="Travel">Hips travel to the excluded end frame, in the frame of the character facing at the start.</param>
/// <param name="FacingRadians">Facing change over the cycle, positive to the left.</param>
/// <param name="Speed">Planar reference speed in metres per second.</param>
/// <param name="Direction">Planar unit travel direction in the start facing frame, or zero.</param>
public sealed record GaitCycleMeasurement(int Period, Vector3 Travel, double FacingRadians, double Speed, Vector3 Direction);

/// <summary>One stationary-turn landmark: a frame of the original take, its cycle phase and its angular progress.</summary>
/// <param name="Frame">Sample index of the original take; subtract the approved range start for the trimmed take.</param>
/// <param name="Phase">Cycle phase in [0, 1).</param>
/// <param name="ProgressRadians">Signed facing progress from the range start.</param>
public sealed record TurnLandmark(int Frame, double Phase, double ProgressRadians);

/// <summary>One foot's lift, toe and recovery landmarks within a turn episode.</summary>
public sealed record TurnFoot(string Foot, TurnLandmark Lift, TurnLandmark Toe, TurnLandmark Recovery);

/// <summary>A locomotion turn role's approved turn episode (TOOL-ANIM project format).</summary>
/// <param name="SignedSpanRadians">Net signed facing change over the episode, positive to the left.</param>
/// <param name="DurationSeconds">Episode duration.</param>
/// <param name="AngularRateRadiansPerSecond">Representative signed angular rate.</param>
/// <param name="Feet">Both feet, in the order recorded.</param>
/// <param name="FacingConvention">Declared facing convention.</param>
/// <param name="SignConvention">Declared sign convention.</param>
/// <param name="LiftMeasurement">Declared lift measurement convention.</param>
public sealed record TurnMeasurement(
    double SignedSpanRadians,
    double DurationSeconds,
    double AngularRateRadiansPerSecond,
    IReadOnlyList<TurnFoot> Feet,
    string FacingConvention,
    string SignConvention,
    string LiftMeasurement);

/// <summary>
/// Parses the measurement records an animation project attaches to its imported take Animations. Input is the plain
/// object graph of the record (dictionaries keyed by field name, lists, numbers and strings); unknown or missing
/// fields are rejected so that a record never silently loses meaning.
/// </summary>
public static class LocomotionMeasurements
{
    /// <summary>Measurement record name of gait roles.</summary>
    public const string GaitCycle = "gait_cycle";

    /// <summary>Measurement record name of turn roles.</summary>
    public const string TurnReference = "turn_reference";

    /// <summary>Measurement record name of idle loops.</summary>
    public const string IdleLoop = "idle_loop";

    /// <summary>Feet a turn episode must cover.</summary>
    public static IReadOnlyList<string> Feet { get; } = ["LeftFoot", "RightFoot"];

    /// <summary>Parses a gait cycle record.</summary>
    /// <exception cref="InvalidDataException">Thrown when the record is malformed.</exception>
    public static GaitCycleMeasurement ParseGaitCycle(object? record)
    {
        IReadOnlyDictionary<string, object?> fields = Fields(record, GaitCycle, "period", "travel", "facing_radians", "speed", "direction");
        int period = Integer(fields["period"], "period");
        double speed = Number(fields["speed"], "speed");
        return period <= 0 ? throw Invalid(GaitCycle, "period", "must be positive")
            : speed < 0 ? throw Invalid(GaitCycle, "speed", "must not be negative")
            : new GaitCycleMeasurement(period, Vector(fields["travel"], "travel"), Number(fields["facing_radians"], "facing_radians"),
                speed, Vector(fields["direction"], "direction"));
    }

    /// <summary>Parses a turn reference record.</summary>
    /// <exception cref="InvalidDataException">Thrown when the record is malformed.</exception>
    public static TurnMeasurement ParseTurnReference(object? record)
    {
        IReadOnlyDictionary<string, object?> fields = Fields(record, TurnReference,
            "signed_span_radians", "duration_seconds", "angular_rate_radians_per_second", "feet", "conventions");
        if (fields["feet"] is not IReadOnlyList<object?> { Count: 2 } rawFeet)
        {
            throw Invalid(TurnReference, "feet", "must list both feet");
        }

        List<TurnFoot> feet = [];
        foreach (object? rawFoot in rawFeet)
        {
            IReadOnlyDictionary<string, object?> foot = Fields(rawFoot, TurnReference + ".feet", "foot", "lift", "toe", "recovery");
            string name = foot["foot"] as string ?? throw Invalid(TurnReference, "feet.foot", "must be text");
            feet.Add(new TurnFoot(name, Landmark(foot["lift"], "lift"), Landmark(foot["toe"], "toe"), Landmark(foot["recovery"], "recovery")));
        }

        if (!feet.Select(foot => foot.Foot).Order(StringComparer.Ordinal).SequenceEqual(Feet))
        {
            throw Invalid(TurnReference, "feet", "must cover LeftFoot and RightFoot once each");
        }

        IReadOnlyDictionary<string, object?> conventions = Fields(fields["conventions"], TurnReference + ".conventions",
            "facing", "sign", "lift_measurement");
        double span = Number(fields["signed_span_radians"], "signed_span_radians");
        double duration = Number(fields["duration_seconds"], "duration_seconds");
        return span == 0 ? throw Invalid(TurnReference, "signed_span_radians", "must not be zero")
            : duration <= 0 ? throw Invalid(TurnReference, "duration_seconds", "must be positive")
            : new TurnMeasurement(span, duration, Number(fields["angular_rate_radians_per_second"], "angular_rate_radians_per_second"),
                feet.AsReadOnly(), Text(conventions["facing"], "conventions.facing"), Text(conventions["sign"], "conventions.sign"),
                Text(conventions["lift_measurement"], "conventions.lift_measurement"));

        static TurnLandmark Landmark(object? value, string name)
        {
            IReadOnlyDictionary<string, object?> landmark = Fields(value, TurnReference + ".feet." + name, "frame", "phase", "progress_radians");
            return new TurnLandmark(Integer(landmark["frame"], name + ".frame"), Number(landmark["phase"], name + ".phase"),
                Number(landmark["progress_radians"], name + ".progress_radians"));
        }
    }

    /// <summary>Checks an idle loop record, which carries no fields.</summary>
    /// <exception cref="InvalidDataException">Thrown when the record is malformed.</exception>
    public static void CheckIdleLoop(object? record) => _ = Fields(record, IdleLoop);

    private static IReadOnlyDictionary<string, object?> Fields(object? record, string name, params string[] required)
    {
        if (record is not IReadOnlyDictionary<string, object?> fields)
        {
            throw Invalid(name, "", "must be an object");
        }

        foreach (string key in fields.Keys)
        {
            if (!required.Contains(key))
            {
                throw Invalid(name, key, "is not a known field");
            }
        }

        foreach (string key in required)
        {
            if (!fields.ContainsKey(key))
            {
                throw Invalid(name, key, "is missing");
            }
        }

        return fields;
    }

    private static double Number(object? value, string field) => value switch
    {
        double number when double.IsFinite(number) => number,
        float number when float.IsFinite(number) => number,
        int number => number,
        long number => number,
        _ => throw Invalid("measurement", field, "must be a finite number")
    };

    private static int Integer(object? value, string field)
    {
        double number = Number(value, field);
        return number == Math.Floor(number) && number is >= int.MinValue and <= int.MaxValue
            ? (int)number
            : throw Invalid("measurement", field, "must be an integer");
    }

    private static Vector3 Vector(object? value, string field)
        => value is IReadOnlyList<object?> { Count: 3 } row
            ? new Vector3((float)Number(row[0], field), (float)Number(row[1], field), (float)Number(row[2], field))
            : throw Invalid("measurement", field, "must be an [x, y, z] vector");

    private static string Text(object? value, string field)
        => value is string text && !string.IsNullOrWhiteSpace(text) ? text : throw Invalid("measurement", field, "must be text");

    private static InvalidDataException Invalid(string record, string field, string reason)
        => new($"Measurement record '{record}'{(field.Length > 0 ? $", field '{field}'" : "")} {reason}.");
}
