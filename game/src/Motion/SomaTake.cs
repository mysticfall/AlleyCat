using Godot;

namespace AlleyCat.Motion;

/// <summary>The rest layout of an imported animation project's SOMA skeleton, used to evaluate take Animations.</summary>
public sealed class SomaProjectSkeleton
{
    private readonly Dictionary<string, int> _bones;

    /// <summary>Captures the layout of an imported project skeleton.</summary>
    public SomaProjectSkeleton(Skeleton3D skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        int count = skeleton.GetBoneCount();
        Names = [.. Enumerable.Range(0, count).Select(skeleton.GetBoneName)];
        Parents = [.. Enumerable.Range(0, count).Select(skeleton.GetBoneParent)];
        Rest = [.. Enumerable.Range(0, count).Select(skeleton.GetBoneRest)];
        GlobalRest = [.. Enumerable.Range(0, count).Select(skeleton.GetBoneGlobalRest)];
        _bones = Enumerable.Range(0, count).ToDictionary(bone => Names[bone], bone => bone, StringComparer.Ordinal);
    }

    /// <summary>Bone names in skeleton order.</summary>
    public string[] Names
    {
        get;
    }

    /// <summary>Parent bone indices, or -1 for roots.</summary>
    public int[] Parents
    {
        get;
    }

    /// <summary>Local rest transforms.</summary>
    public Transform3D[] Rest
    {
        get;
    }

    /// <summary>Skeleton-space rest transforms.</summary>
    public Transform3D[] GlobalRest
    {
        get;
    }

    /// <summary>Finds a bone by name, or -1.</summary>
    public int Find(string name) => _bones.GetValueOrDefault(name, -1);
}

/// <summary>
/// One imported project take sampled onto canonical SOMA poses at its source rate (ANIM-002 TR1, ANIM-003 TR12).
/// Each frame holds the 77 canonical, identity-rest, parent-local transforms in <see cref="SomaMotionData" /> joint
/// order; the root is the Hips in the project's Y-up, forward +Z frame. Frames are the approved range only: looping
/// takes end one frame before their excluded end, turn episodes include their end pose.
/// </summary>
public sealed class SomaTake
{
    private readonly Transform3D[][] _frames;
    private readonly double[] _legHeadings;

    /// <summary>Samples a take Animation of an imported project.</summary>
    /// <exception cref="InvalidDataException">Thrown when the take does not match the SOMA layout or source rate.</exception>
    public SomaTake(string name, Animation animation, SomaProjectSkeleton skeleton, SomaMotionData calibration)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(calibration);
        Name = name;
        Category = Meta(animation, "category").AsString();
        Role = Meta(animation, "role").AsString();
        double rate = Meta(animation, "frame_rate").AsDouble();
        if (Math.Abs(rate - SourcePhaseClock.FramesPerSecond) > 1e-9)
        {
            throw new InvalidDataException($"Take '{name}' is sampled at {rate} fps; the SOMA interface requires {SourcePhaseClock.FramesPerSecond} fps.");
        }

        RangeStart = animation.HasMeta("range_start") ? Meta(animation, "range_start").AsInt32() : 0;
        Measurements = PlainVariant.From(Meta(animation, "measurements")) as IReadOnlyDictionary<string, object?>
            ?? throw new InvalidDataException($"Take '{name}' has no measurement records.");
        Loops = animation.LoopMode != Animation.LoopModeEnum.None;
        int spans = (int)Math.Round(animation.Length * rate);
        FrameCount = spans + (Loops ? 0 : 1);
        if (spans <= 0)
        {
            throw new InvalidDataException($"Take '{name}' has no frames.");
        }

        int joints = calibration.Names.Length;
        int[] canonical = new int[joints];
        for (int j = 0; j < joints; j++)
        {
            canonical[j] = skeleton.Find(calibration.Names[j]);
            if (canonical[j] < 0)
            {
                throw new InvalidDataException($"Take '{name}': the project skeleton lacks SOMA joint '{calibration.Names[j]}'.");
            }
        }

        List<(int Track, int Bone, Animation.TrackType Type)> tracks = [];
        for (int track = 0; track < animation.GetTrackCount(); track++)
        {
            Animation.TrackType type = animation.TrackGetType(track);
            NodePath path = animation.TrackGetPath(track);
            // Scale is not part of the canonical pose: SOMA joints are rigid and canonical rotations are orthonormal.
            if (type is Animation.TrackType.Position3D or Animation.TrackType.Rotation3D
                && path.GetSubNameCount() > 0 && skeleton.Find(path.GetSubName(0)) is var bone and >= 0)
            {
                tracks.Add((track, bone, type));
            }
        }

        int bones = skeleton.Names.Length;
        var local = new Transform3D[bones];
        var global = new Transform3D[bones];
        var rotations = new Basis[joints];
        int left = skeleton.Find("LeftLeg"), right = skeleton.Find("RightLeg");
        _frames = new Transform3D[FrameCount][];
        _legHeadings = new double[FrameCount];
        for (int frame = 0; frame < FrameCount; frame++)
        {
            double time = Math.Min(frame / rate, animation.Length);
            Array.Copy(skeleton.Rest, local, bones);
            foreach ((int track, int bone, Animation.TrackType type) in tracks)
            {
                Transform3D pose = local[bone];
                if (type == Animation.TrackType.Position3D)
                {
                    pose.Origin = animation.PositionTrackInterpolate(track, time);
                }
                else
                {
                    pose.Basis = new Basis(animation.RotationTrackInterpolate(track, time).Normalized());
                }

                local[bone] = pose;
            }

            for (int bone = 0; bone < bones; bone++)
            {
                int parent = skeleton.Parents[bone];
                global[bone] = parent < 0 ? local[bone] : global[parent] * local[bone];
            }

            var pose77 = new Transform3D[joints];
            for (int j = 0; j < joints; j++)
            {
                int bone = canonical[j];
                rotations[j] = (global[bone].Basis.Orthonormalized() * skeleton.GlobalRest[bone].Basis.Orthonormalized().Inverse()).Orthonormalized();
                int parent = calibration.Parents[j];
                if (parent < 0)
                {
                    pose77[j] = new Transform3D(rotations[j], global[bone].Origin);
                }
                else
                {
                    Basis inverse = rotations[parent].Inverse();
                    pose77[j] = new Transform3D((inverse * rotations[j]).Orthonormalized(),
                        inverse * (global[bone].Origin - global[canonical[parent]].Origin));
                }

                if (!pose77[j].Origin.IsFinite() || !pose77[j].Basis.GetRotationQuaternion().IsFinite())
                {
                    throw new InvalidDataException($"Take '{name}' has a non-finite pose at frame {frame}.");
                }
            }

            _frames[frame] = pose77;
            _legHeadings[frame] = left >= 0 && right >= 0 ? LegHeading(global[left].Origin - global[right].Origin) : 0;
        }
    }

    /// <summary>The imported take Animation name.</summary>
    public string Name
    {
        get;
    }

    /// <summary>The category this take was made for.</summary>
    public string Category
    {
        get;
    }

    /// <summary>The role this take was made for.</summary>
    public string Role
    {
        get;
    }

    /// <summary>First frame of the approved range within the original take; landmark frames are relative to it.</summary>
    public int RangeStart
    {
        get;
    }

    /// <summary>Whether the take loops for presentation (idle loops and gait cycles).</summary>
    public bool Loops
    {
        get;
    }

    /// <summary>Number of sampled frames.</summary>
    public int FrameCount
    {
        get;
    }

    /// <summary>Presentation length in seconds: the period of looping takes, the episode of others.</summary>
    public double Length => (Loops ? FrameCount : FrameCount - 1) / (double)SourcePhaseClock.FramesPerSecond;

    /// <summary>Canonical joint count.</summary>
    public int JointCount => _frames[0].Length;

    /// <summary>The take's measurement records, keyed by record name.</summary>
    public IReadOnlyDictionary<string, object?> Measurements
    {
        get;
    }

    /// <summary>The gait cycle record of a gait take.</summary>
    /// <exception cref="InvalidDataException">Thrown when the take has no valid gait cycle record.</exception>
    public GaitCycleMeasurement GaitCycle => field ??= LocomotionMeasurements.ParseGaitCycle(Record(LocomotionMeasurements.GaitCycle));

    /// <summary>The turn reference record of a turn take.</summary>
    /// <exception cref="InvalidDataException">Thrown when the take has no valid turn reference record.</exception>
    public TurnMeasurement TurnReference => field ??= LocomotionMeasurements.ParseTurnReference(Record(LocomotionMeasurements.TurnReference));

    /// <summary>One sampled frame; callers must not modify it.</summary>
    public ReadOnlySpan<Transform3D> Frame(int index) => _frames[index];

    /// <summary>
    /// Facing at a frame under the project measurement convention: perpendicular to RightLeg→LeftLeg,
    /// <c>atan2(forward.x, forward.z)</c>, left positive.
    /// </summary>
    public double LegHeadingAt(int index) => _legHeadings[index];

    /// <summary>Wraps a looping time into the period, or clamps a finite one into the episode.</summary>
    public double Wrap(double time)
    {
        double length = Length;
        if (length <= 0)
        {
            return 0;
        }

        if (!Loops)
        {
            return Math.Clamp(time, 0, length);
        }

        double wrapped = time % length;
        return wrapped < 0 ? wrapped + length : wrapped;
    }

    /// <summary>Writes the interpolated canonical pose at a time into a caller-owned buffer.</summary>
    public void Sample(double time, Span<Transform3D> local)
    {
        double frame = Wrap(time) * SourcePhaseClock.FramesPerSecond;
        int a = Math.Min((int)Math.Floor(frame), FrameCount - 1);
        int b = Loops ? (a + 1) % FrameCount : Math.Min(a + 1, FrameCount - 1);
        float weight = (float)(frame - a);
        Transform3D[] from = _frames[a], to = _frames[b];
        for (int j = 0; j < local.Length; j++)
        {
            local[j] = SomaMotionData.Blend(from[j], to[j], weight);
        }
    }

    internal static double LegHeading(Vector3 leftMinusRight)
        => Math.Atan2(-leftMinusRight.Z, leftMinusRight.X);

    private object? Record(string name)
        => Measurements.TryGetValue(name, out object? record)
            ? record
            : throw new InvalidDataException($"Take '{Name}' ({Category}/{Role}) has no '{name}' measurement record.");

    private static Variant Meta(Animation animation, string key)
        => animation.HasMeta(key) ? animation.GetMeta(key) : throw new InvalidDataException($"Take Animation '{animation.ResourceName}' lacks '{key}' metadata.");
}
