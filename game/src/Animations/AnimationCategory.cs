namespace AlleyCat.Animations;

/// <summary>
/// Variant animation categories covered by the ANIM-003 animation catalogue.
/// </summary>
public enum AnimationCategory
{
    /// <summary>An idle loop played through the SOMA presentation rig.</summary>
    Idle,

    /// <summary>A locomotion variant whose eight role takes form an ANIM-002 locomotion set.</summary>
    Locomotion
}

/// <summary>
/// Helpers for the authored names of <see cref="AnimationCategory" /> values.
/// </summary>
public static class AnimationCategoryNames
{
    /// <summary>Authored name of <see cref="AnimationCategory.Idle" />.</summary>
    public const string Idle = "idle";

    /// <summary>Authored name of <see cref="AnimationCategory.Locomotion" />.</summary>
    public const string Locomotion = "locomotion";

    /// <summary>The single role of an idle variant: its loop.</summary>
    public const string IdleLoop = "loop";

    /// <summary>The ANIM-002 locomotion roles, in authoring order.</summary>
    public static IReadOnlyList<string> LocomotionRoles
    {
        get;
    } =
        ["forward", "backward", "left_noncross", "right_noncross", "left_cross", "right_cross", "left_turn", "right_turn"];

    /// <summary>The roles every variant of a category carries a take for.</summary>
    public static IReadOnlyList<string> Roles(this AnimationCategory category) => category switch
    {
        AnimationCategory.Idle => [IdleLoop],
        AnimationCategory.Locomotion => LocomotionRoles,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    };

    /// <summary>Returns the authored, lowercase name of a category.</summary>
    public static string ToName(this AnimationCategory category) => category switch
    {
        AnimationCategory.Idle => Idle,
        AnimationCategory.Locomotion => Locomotion,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    };

    /// <summary>Parses an authored category name.</summary>
    public static bool TryParse(string? name, out AnimationCategory category)
    {
        switch (name)
        {
            case Idle:
                category = AnimationCategory.Idle;
                return true;
            case Locomotion:
                category = AnimationCategory.Locomotion;
                return true;
            default:
                category = default;
                return false;
        }
    }
}
