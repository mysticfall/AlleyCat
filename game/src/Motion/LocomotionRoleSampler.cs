using Godot;

namespace AlleyCat.Motion;

/// <summary>
/// Role and elapsed-phase sampling over one ANIM-002 locomotion set: a variant's eight role takes for one body type,
/// each repeated over its approved cycle or turn episode. Controllers retain intent, route and worker ownership.
/// </summary>
public sealed class LocomotionRoleSampler
{
    private sealed record Content(SomaTake Take, int Period, Transform3D Travel, bool AngularEpisode, float ReferenceSpeed,
        float ReferenceAngularVelocity, Transform3D GuideRoot, StationaryTurnReference? Turn);

    private readonly Dictionary<string, Content> _roles = [];
    private readonly SourcePhaseClock _clock = new();
    private readonly Transform3D[] _window;
    private readonly int[] _windowFrames = new int[4];
    private readonly long[] _windowCycles = new long[4];
    private readonly int _joints;
    private Content? _active;
    private bool _explicitTurnSelection;

    /// <summary>Selected source identity; never a claim about displayed gait/contact.</summary>
    public SourcePhaseClock.Selection Selection
    {
        get; private set;
    }

    /// <summary>The variant and body this set belongs to, for example <c>default/female</c>.</summary>
    public string Identity
    {
        get;
    }

    /// <summary>Current role, or empty when idle.</summary>
    public string Role => _active?.Take.Role ?? "";

    /// <summary>Measured planar reference speed of the current role; turns report their measured net drift.</summary>
    public float ReferenceSpeed => _active?.ReferenceSpeed ?? 0;

    /// <summary>Forward reference speed, for the player's backward-speed ratio; source measurements stay unchanged.</summary>
    public float ForwardReferenceSpeed => _roles["forward"].ReferenceSpeed;

    /// <summary>Stable authored root reference for guide diagnostics; never feeds generated sway into held intent.</summary>
    internal Transform3D GuideRoot => _active?.GuideRoot ?? _roles["forward"].GuideRoot;

    /// <summary>Representative signed turn rate; reading it does not activate or advance a second source clock.</summary>
    public float TurnReferenceAngularVelocity(bool left) => _roles[left ? "left_turn" : "right_turn"].ReferenceAngularVelocity;

    /// <summary>Binds all eight roles of one variant and body type, with their measurement records.</summary>
    /// <param name="identity">Variant and body identity, used in clock keys and diagnostics.</param>
    /// <param name="takes">The take of every ANIM-002 role.</param>
    /// <param name="calibration">The SOMA joint layout.</param>
    /// <exception cref="InvalidDataException">Thrown when a role is missing or its measurements disagree with its take.</exception>
    public LocomotionRoleSampler(string identity, IReadOnlyDictionary<string, SomaTake> takes, SomaMotionData calibration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(takes);
        ArgumentNullException.ThrowIfNull(calibration);
        Identity = identity;
        _joints = calibration.Names.Length;
        string[] required = ["forward", "backward", "left_noncross", "right_noncross", "left_cross", "right_cross", "left_turn", "right_turn"];
        if (takes.Count != required.Length || required.Any(role => !takes.ContainsKey(role)))
        {
            throw new InvalidDataException($"Locomotion set {identity} must bind exactly the eight ANIM-002 roles.");
        }

        foreach ((string role, SomaTake take) in takes)
        {
            if (take.Role != role || take.Category != "locomotion" || take.JointCount != _joints)
            {
                throw new InvalidDataException($"Locomotion set {identity}: take '{take.Name}' is not a {role} locomotion take.");
            }

            try
            {
                _roles.Add(role, role.EndsWith("_turn", StringComparison.Ordinal) ? Turn(role, take) : Gait(take));
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"Locomotion set {identity}, role {role} (take '{take.Name}'): {error.Message}", error);
            }
        }

        _window = new Transform3D[_joints * 4];
    }

    private static Content Gait(SomaTake take)
    {
        GaitCycleMeasurement cycle = take.GaitCycle;
        if (!take.Loops || cycle.Period != take.FrameCount)
        {
            throw new InvalidDataException($"gait cycle period {cycle.Period} does not match the {take.FrameCount}-frame looping take");
        }

        // The excluded end frame is trimmed on import, so the cycle transform comes from the approved measurement:
        // travel is expressed in the start facing frame, facing is the change to the excluded end frame.
        Transform3D root = take.Frame(0)[0];
        var start = new Vector3(root.Origin.X, 0, root.Origin.Z);
        Vector3 travel = new Basis(Vector3.Up, (float)take.LegHeadingAt(0)) * new Vector3(cycle.Travel.X, 0, cycle.Travel.Z);
        var turn = new Basis(Vector3.Up, (float)cycle.FacingRadians);
        var transform = new Transform3D(turn, start + travel - (turn * start));
        double seconds = cycle.Period / (double)SourcePhaseClock.FramesPerSecond;
        return new Content(take, cycle.Period, transform, false, (float)cycle.Speed, (float)(cycle.FacingRadians / seconds), root, null);
    }

    private static Content Turn(string role, SomaTake take)
    {
        TurnMeasurement record = take.TurnReference;
        if (take.Loops)
        {
            throw new InvalidDataException("turn episode must not loop for presentation");
        }

        int period = take.FrameCount - 1;
        var reference = new StationaryTurnReference(role, [.. Enumerable.Range(0, take.FrameCount).Select(take.LegHeadingAt)], record, take.RangeStart);
        // Turn episodes keep their end pose, so the cycle transform is measured between the first and end frames under
        // the record's facing convention.
        Transform3D first = take.Frame(0)[0], end = take.Frame(period)[0];
        Transform3D transform = Planar(end.Origin, take.LegHeadingAt(period)) * Planar(first.Origin, take.LegHeadingAt(0)).AffineInverse();
        float drift = new Vector2(end.Origin.X - first.Origin.X, end.Origin.Z - first.Origin.Z).Length() / (float)record.DurationSeconds;
        return new Content(take, period, transform, true, drift, (float)record.AngularRateRadiansPerSecond, first, reference);

        static Transform3D Planar(Vector3 origin, double heading)
        {
            return new(new Basis(Vector3.Up, (float)heading), new Vector3(origin.X, 0, origin.Z));
        }
    }

    /// <summary>Forward-axis component tolerance, not stick magnitude: either signed fore/aft component selects crossing.</summary>
    public static string Classify(Vector2 movement, float turn, float nearZero)
    {
        return !movement.IsFinite() || !float.IsFinite(turn) || !float.IsFinite(nearZero) || nearZero < 0
            ? throw new ArgumentOutOfRangeException(nameof(movement))
            : movement != Vector2.Zero
            ? Math.Abs(movement.X) <= nearZero
                ? movement.Y < 0 ? "backward" : "forward"
                : (movement.X < 0 ? "left" : "right") + (Math.Abs(movement.Y) <= nearZero ? "_noncross" : "_cross")
            : turn == 0 ? "" : turn < 0 ? "left_turn" : "right_turn";
    }

    /// <summary>Role change initialises phase once; optional horizon aligns repeatable turn episodes' first future to entry.</summary>
    public bool SetIntent(string role, double now, double targetHorizon = 0)
    {
        if (role == Role)
        {
            return false;
        }
        if (!double.IsFinite(targetHorizon) || targetHorizon < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetHorizon));
        }
        _clock.Stop(now);
        _explicitTurnSelection = false;
        _active = role.Length == 0 ? null : _roles[role];
        if (_active is { } c)
        {
            int period = c.Period;
            // Explicit intended initial phase, not an activation-time/range rewrite or a per-request clock reset.
            double offset = c.AngularEpisode ? (period - (targetHorizon * SourcePhaseClock.FramesPerSecond % period)) % period : 0;
            _clock.Activate(Identity + "/" + role, 0, period - 1, now, period, offset);
        }
        Selection = _clock.Select(now, 0);
        return true;
    }

    /// <summary>Four ordered raw samples including SE2 wrap. Only target placement/scaling, no articulation repair.</summary>
    public Transform3D[][] Targets(double now, double horizon, Basis facing, Vector3 ground, float translationScale = 1)
    {
        Content c = _active ?? throw new InvalidOperationException("No selected source role.");
        _explicitTurnSelection = false;
        Selection = _clock.Select(now, horizon);
        if (!Selection.Available)
        {
            throw new InvalidOperationException("Source phase unavailable.");
        }
        CopyCycleWindow(c, Selection.WindowStart);
        Transform3D root = _window[0];
        Basis placement = facing * new Basis(Vector3.Up, -SourceCycle.HipsHeading(root));
        var target = new Transform3D[4][];
        for (int i = 0; i < 4; i++)
        {
            target[i] = _window.AsSpan(i * _joints, _joints).ToArray();
            Vector3 delta = target[i][0].Origin - root.Origin;
            delta.X *= translationScale;
            delta.Z *= translationScale;
            delta.Y = target[i][0].Origin.Y;
            target[i][0] = new Transform3D(placement * target[i][0].Basis, ground + (placement * delta));
        }
        return target;
    }

    /// <summary>
    /// Four raw repeated source samples of a role from a virtual frame, before any placement; diagnostic and test
    /// access only. Does not change the selected role or clock.
    /// </summary>
    internal Transform3D[][] SourceWindow(string role, int virtualFrame)
    {
        CopyCycleWindow(_roles[role], virtualFrame);
        return [.. Enumerable.Range(0, 4).Select(i => _window.AsSpan(i * _joints, _joints).ToArray())];
    }

    /// <summary>The take bound to a role, as source identity in diagnostics.</summary>
    internal string RoleSource(string role) => _roles[role].Take.Name;

    internal Transform3D[][] FiniteTurnTargets(string role, double now, int virtualFrame, int localPhase, double cycleStart, double scale, Vector3 ground)
    {
        _ = SetIntent(role, now);
        _explicitTurnSelection = true;
        Content c = _active!;
        StationaryTurnReference reference = TurnReference(role);
        CopyCycleWindow(c, virtualFrame);
        Transform3D root = _window[0];
        double firstYaw = AngularTurnCycle.MapYaw(reference, cycleStart, scale, localPhase);
        var placement = new Basis(Vector3.Up, (float)(firstYaw - Facing(c, 0)));
        var target = new Transform3D[4][];
        for (int i = 0; i < 4; i++)
        {
            target[i] = _window.AsSpan(i * _joints, _joints).ToArray();
            Transform3D sample = target[i][0];
            Vector3 delta = sample.Origin - root.Origin;
            delta.Y = sample.Origin.Y;
            double yaw = AngularTurnCycle.MapYaw(reference, cycleStart, scale, localPhase + i);
            target[i][0] = new(new Basis(Vector3.Up, (float)(yaw - Facing(c, i))) * sample.Basis, ground + (placement * delta));
        }
        Selection = new SourcePhaseClock.Selection(Selection.Revision, Identity + "/" + role,
            virtualFrame, virtualFrame, virtualFrame, true)
        {
            CycleIndex = virtualFrame / reference.Period,
            InCycleFrame = localPhase
        };
        return target;
    }

    internal StationaryTurnReference TurnReference(string role)
        => _roles[role].Turn ?? throw new InvalidOperationException($"Role {role} is not a turn episode.");

    // Facing of window sample i under the turn record's convention: the source frame's facing advanced by the
    // accumulated episode transform.
    private double Facing(Content c, int sample)
        => c.Take.LegHeadingAt(_windowFrames[sample]) + (_windowCycles[sample] * SourceCycle.HipsHeading(c.Travel));

    // Raw repeated sampling; only root travel/facing is accumulated. Never modify local articulation.
    private void CopyCycleWindow(Content c, int virtualFrame)
    {
        for (int i = 0; i < 4; i++)
        {
            SourceCycle.Sample sample = SourceCycle.Locate(0, c.Period, checked(virtualFrame + i));
            Span<Transform3D> pose = _window.AsSpan(i * _joints, _joints);
            c.Take.Frame(sample.OriginalFrame).CopyTo(pose);
            pose[0] = SourceCycle.AccumulatedTravel(c.Travel, sample.CycleIndex) * pose[0];
            _windowFrames[i] = sample.OriginalFrame;
            _windowCycles[i] = sample.CycleIndex;
        }
    }

    // Snapshot only when the opt-in recorder observes a real submission; no mutable sampler is handed to IO.
    internal object RecordingSnapshot() => new
    {
        role = Role,
        selection = Selection,
        fps = SourcePhaseClock.FramesPerSecond,
        initialPhaseFrames = _explicitTurnSelection ? 0 : _clock.InitialPhaseFrames,
        policy = _explicitTurnSelection ? "allocated angular cycle; primary source lift" : "default-elapsed-clock",
        set = Identity,
        take = _active?.Take.Name,
        metadata = _active is { } c ? new
        {
            c.Take.RangeStart,
            c.ReferenceSpeed,
            c.ReferenceAngularVelocity,
            c.Period,
            c.AngularEpisode,
            accumulatedEpisodeTransform = Navigation.Recording.NavigationRecordingSink.Pack([c.Travel]),
            samples = Selection.Available
                ? Enumerable.Range(Selection.WindowStart, 4).Select(frame => SourceCycle.Locate(0, c.Period, frame)).ToArray()
                : []
        } : null
    };
}
