namespace AlleyCat.Motion;

/// <summary>
/// A turn take's approved episode bound to its measured turn reference (ANIM-002 TR1–TR2 and the stationary-turn
/// angular mapping). Frames are local to the trimmed take: frame 0 is the episode start and <see cref="Period" /> its
/// end. Joint-origin landmarks are source cues, not contact observations.
/// </summary>
internal sealed class StationaryTurnReference
{
    /// <summary>The facing convention the runtime implements.</summary>
    internal const string FacingConvention = "Facing is the horizontal direction perpendicular to RightLeg->LeftLeg, measured as "
        + "atan2(forward.x, forward.z); +Y up, canonical forward +Z, left positive.";

    /// <summary>The sign convention the runtime implements.</summary>
    internal const string SignConvention = "Angular progress is the unwrapped facing change from the range start; positive turns left, "
        + "negative turns right.";

    /// <summary>One primary foot cue: its lift with the associated toe and recovery landmarks, in local frames.</summary>
    internal sealed record FootEvent(string Foot, int Frame, double PhaseSeconds, double Angle,
        int ToeFrame, double ToeAngle, int RecoveryFrame, double RecoveryAngle);

    private const double AngleTolerance = 1e-3;
    private readonly double[] _angles;

    internal string Role
    {
        get;
    }

    /// <summary>First episode frame; always 0 for a trimmed take.</summary>
    internal static int First => 0;

    internal int Period
    {
        get;
    }

    internal double SignedSpan
    {
        get;
    }

    internal double Sign => Math.Sign(SignedSpan);

    internal double Rate => Math.Abs(SignedSpan) * SourcePhaseClock.FramesPerSecond / Period;

    /// <summary>Primary foot cues ordered by lift frame.</summary>
    internal IReadOnlyList<FootEvent> Feet
    {
        get;
    }

    /// <summary>Binds a turn record to the facing of each episode frame.</summary>
    /// <param name="role"><c>left_turn</c> or <c>right_turn</c>.</param>
    /// <param name="headings">Facing of frames 0 to <see cref="Period" /> under the record's convention.</param>
    /// <param name="record">The take's turn reference record.</param>
    /// <param name="rangeStart">Approved range start within the original take; landmark frames are relative to it.</param>
    /// <exception cref="InvalidDataException">Thrown when the record disagrees with the episode.</exception>
    internal StationaryTurnReference(string role, IReadOnlyList<double> headings, TurnMeasurement record, int rangeStart)
    {
        ArgumentNullException.ThrowIfNull(headings);
        ArgumentNullException.ThrowIfNull(record);
        Role = role;
        Period = headings.Count - 1;
        Check(Period > 0 && role is "left_turn" or "right_turn", "Turn episode requires a turn role and at least two frames.");
        Check(record.FacingConvention == FacingConvention && record.SignConvention == SignConvention,
            "Unsupported turn facing or sign convention.");
        SignedSpan = record.SignedSpanRadians;
        Check(Math.Sign(SignedSpan) == (role == "left_turn" ? 1 : -1), "Turn span has the wrong sign for its role.");
        Check(Math.Abs(record.DurationSeconds - (Period / (double)SourcePhaseClock.FramesPerSecond)) < 1e-3
            && Math.Abs(record.AngularRateRadiansPerSecond - (SignedSpan / record.DurationSeconds)) < 1e-3,
            "Turn duration or rate disagrees with the episode.");
        _angles = new double[Period + 1];
        double accumulated = 0;
        double[] progress = new double[Period + 1];
        for (int i = 1; i <= Period; i++)
        {
            Check(double.IsFinite(headings[i]), "Non-finite turn facing.");
            accumulated += Math.IEEERemainder(headings[i] - headings[i - 1], Math.Tau);
            progress[i] = accumulated;
        }

        for (int i = 0; i <= Period; i++)
        {
            _angles[i] = progress[i] * Sign;
        }

        Check(Math.Abs(accumulated - SignedSpan) < AngleTolerance, "Measured turn span disagrees with the episode.");
        var feet = new List<FootEvent>();
        foreach (TurnFoot foot in record.Feet.OrderBy(foot => foot.Lift.Frame))
        {
            int lift = Local(foot.Lift), toe = Local(foot.Toe), recovery = Local(foot.Recovery);
            Check(recovery > lift && (feet.Count == 0 || lift > feet[^1].Frame), "Turn foot cues are out of order.");
            feet.Add(new FootEvent(foot.Foot, lift, lift / (double)SourcePhaseClock.FramesPerSecond, Sign * Angle(lift),
                toe, Sign * Angle(toe), recovery, Sign * Angle(recovery)));
        }

        Check(feet.Count == 2 && feet[0].Foot != feet[1].Foot, "Both turn foot cues are required.");
        Feet = feet.AsReadOnly();

        int Local(TurnLandmark landmark)
        {
            int frame = landmark.Frame - rangeStart;
            Check(frame >= 0 && frame < Period, "Turn landmark lies outside the episode.");
            Check(Math.Abs(landmark.Phase - (frame / (double)Period)) < 1e-4
                && Math.Abs(landmark.ProgressRadians - progress[frame]) < AngleTolerance,
                "Turn landmark phase or angular progress disagrees with the episode.");
            return frame;
        }
    }

    /// <summary>Positive angular progress at a (possibly fractional, multi-cycle) phase in frames.</summary>
    internal double Angle(double phase)
    {
        if (!double.IsFinite(phase) || phase < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(phase));
        }
        double cycle = Math.Floor(phase / Period), local = phase - (cycle * Period);
        int frame = (int)Math.Floor(local);
        double next = frame + 1 <= Period ? _angles[frame + 1] : _angles[frame];
        return (cycle * Math.Abs(SignedSpan)) + _angles[frame] + ((local - frame) * (next - _angles[frame]));
    }

    private static void Check(bool valid, string message)
    {
        if (!valid)
        {
            throw new InvalidDataException(message);
        }
    }
}
