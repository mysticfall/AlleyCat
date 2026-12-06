using Godot;

namespace AlleyCat.Motion;

/// <summary>Raw repetition of an approved source cycle (ANIM-002 TR4): sample identity and SE2 accumulation.</summary>
public static class SourceCycle
{
    /// <summary>Original sample identity and accumulated repetition count; no inferred displayed foot state.</summary>
    public readonly record struct Sample(int VirtualFrame, int OriginalFrame, long CycleIndex);

    /// <summary>Map each consecutive integer sample separately, including windows crossing multiple short periods.</summary>
    public static Sample Locate(int first, int period, int virtualFrame)
    {
        if (period <= 0 || virtualFrame < first)
        {
            throw new ArgumentOutOfRangeException(nameof(virtualFrame));
        }
        long offset = (long)virtualFrame - first;
        return new Sample(virtualFrame, first + (int)(offset % period), offset / period);
    }

    /// <summary>SE2 group power: translation rotates on subsequent cycles, not repeated world-axis addition.</summary>
    public static Transform3D AccumulatedTravel(Transform3D travel, long cycles)
    {
        if (cycles < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cycles));
        }
        Transform3D result = Transform3D.Identity;
        while (cycles > 0)
        {
            if ((cycles & 1) != 0)
            {
                result *= travel;
            }
            travel *= travel;
            cycles >>= 1;
        }
        return result;
    }

    /// <summary>Canonical Hips facing, <c>atan2(Basis.Z.x, Basis.Z.z)</c>.</summary>
    public static float HipsHeading(Transform3D root) => Mathf.Atan2(root.Basis.Z.X, root.Basis.Z.Z);
}
