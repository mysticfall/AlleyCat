namespace AlleyCat.Animations;

/// <summary>
/// A character's body type for variant take selection (ANIM-003 TR11): the reference rig its SOMA presentation uses.
/// </summary>
public enum AnimationBody
{
    /// <summary>The female reference rig.</summary>
    Female,

    /// <summary>The male reference rig.</summary>
    Male
}

/// <summary>Helpers for the authored names of <see cref="AnimationBody" /> values.</summary>
public static class AnimationBodyNames
{
    /// <summary>Authored name of <see cref="AnimationBody.Female" />.</summary>
    public const string Female = "female";

    /// <summary>Authored name of <see cref="AnimationBody.Male" />.</summary>
    public const string Male = "male";

    /// <summary>Returns the authored, lowercase name of a body type.</summary>
    public static string ToName(this AnimationBody body) => body switch
    {
        AnimationBody.Female => Female,
        AnimationBody.Male => Male,
        _ => throw new ArgumentOutOfRangeException(nameof(body), body, null)
    };

    /// <summary>Parses an authored body name, or a character's SOMA motion model key (for example <c>Female</c>).</summary>
    public static bool TryParse(string? name, out AnimationBody body)
    {
        switch (name?.ToLowerInvariant())
        {
            case Female:
                body = AnimationBody.Female;
                return true;
            case Male:
                body = AnimationBody.Male;
                return true;
            default:
                body = default;
                return false;
        }
    }
}
