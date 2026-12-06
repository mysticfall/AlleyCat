using AlleyCat.Animations;
using AlleyCat.Core.Content;
using AlleyCat.Motion;
using Godot;

namespace AlleyCat.IntegrationTests.Motion;

/// <summary>
/// The core animation project's <c>locomotion/default</c> set (ANIM-003 TR24), resolved exactly as a character's
/// locomotion view resolves it, for motion fixtures that need real authored SOMA poses and measurements.
/// </summary>
internal static class ProjectLocomotionFixture
{
    public const string CoreProject = "res://assets/animations/animations.blend";

    public static SomaMotionData Calibration()
        => new(ProjectSettings.GlobalizePath("res://assets/animations/motionbricks/poses.json"));

    public static AnimationEntry DefaultEntry()
        => AnimationProject.Load(CoreProject, ContentContext.Default).Entries
            .Single(entry => entry is { Category: AnimationCategory.Locomotion, ID: "default" });

    /// <summary>A fresh sampler over the default locomotion set of a body type.</summary>
    public static LocomotionRoleSampler Sampler(SomaMotionData data, AnimationBody body = AnimationBody.Female)
    {
        AnimationEntry entry = DefaultEntry();
        var project = AnimationProject.Of(entry);
        return new LocomotionRoleSampler($"default/{body.ToName()}",
            AnimationCategoryNames.LocomotionRoles.ToDictionary(role => role, role => project.Take(entry.Take(body, role), data)), data);
    }

    /// <summary>One role take of the default locomotion set.</summary>
    public static SomaTake Take(SomaMotionData data, string role, AnimationBody body = AnimationBody.Female)
    {
        AnimationEntry entry = DefaultEntry();
        return AnimationProject.Of(entry).Take(entry.Take(body, role), data);
    }

    /// <summary>
    /// Four consecutive authored forward poses starting at <paramref name="sourceFrame" /> (default: the cycle start).
    /// </summary>
    public static Transform3D[][] Window(SomaMotionData data, int? sourceFrame = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        SomaTake take = Take(data, "forward");
        int first = sourceFrame ?? 0;
        return [.. Enumerable.Range(0, 4).Select(f => take.Frame((first + f) % take.FrameCount).ToArray())];
    }

    /// <summary>One authored pose: the first frame of <see cref="Window" />.</summary>
    public static Transform3D[] Pose(SomaMotionData data) => Window(data)[0];
}
