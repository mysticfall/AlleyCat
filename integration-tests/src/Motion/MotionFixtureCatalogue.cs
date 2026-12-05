using AlleyCat.Animations;
using AlleyCat.IntegrationTests.Animations;

namespace AlleyCat.IntegrationTests.Motion;

/// <summary>
/// Builds the animation catalogue a hand-assembled MotionBricks fixture character needs: locomotion
/// and idles resolve through the character's catalogue, mirroring the reference templates' selected variants and defaults.
/// </summary>
internal static class MotionFixtureCatalogue
{

    /// <summary>
    /// Creates the catalogue: the base template's idle and locomotion defaults, with the NPC role's idle override
    /// when <paramref name="npc" /> is set.
    /// </summary>
    public static AnimationCatalogue Create(bool npc)
    {
        AnimationCatalogue catalogue = new()
        {
            Name = "AnimationCatalogue",
            DefaultLocomotion = "default_female",
            DefaultIdle = npc ? "sad" : "default_female",
        };
        catalogue.AddChild(AnimationFixtureVariants.Layer("FixtureBase",
            AnimationFixtureVariants.Add(AnimationFixtureVariants.DefaultFemaleIdle), AnimationFixtureVariants.Add(AnimationFixtureVariants.Sad), AnimationFixtureVariants.Add(AnimationFixtureVariants.DefaultFemale)));
        return catalogue;
    }
}
