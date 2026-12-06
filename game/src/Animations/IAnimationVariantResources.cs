namespace AlleyCat.Animations;

/// <summary>
/// Resource access used by <see cref="AnimationVariantLoader" />, so that one validation implementation serves catalogue
/// loading and validation while tests can substitute resource checks.
/// </summary>
public interface IAnimationVariantResources
{
    /// <summary>Reads a UTF-8 variant descriptor or reviewed-set file.</summary>
    /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
    string ReadText(string resourcePath);

    /// <summary>Returns whether a file exists at the resolved resource path.</summary>
    bool Exists(string resourcePath);

    /// <summary>Checks that a path is a loadable native <c>Animation</c> resource.</summary>
    /// <returns><see langword="null" /> when accepted; otherwise a reason.</returns>
    string? CheckClip(string resourcePath);

    /// <summary>Checks that the existing reviewed-set loader accepts a set file.</summary>
    /// <returns><see langword="null" /> when accepted; otherwise a reason.</returns>
    string? CheckReviewedSet(string resourcePath);
}
