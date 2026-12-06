using AlleyCat.Animations;
using AlleyCat.IntegrationTests.Animations;

namespace AlleyCat.IntegrationTests.Motion;

/// <summary>
/// Builds the animation catalogue a hand-assembled MotionBricks fixture character needs (ANIM-003 TR6–TR11): idles and
/// locomotion resolve through the character's catalogue from the core project, with the reference templates' defaults.
/// </summary>
internal static class MotionFixtureCatalogue
{
    /// <summary>
    /// Adds the catalogue to a fixture actor, giving it the female SOMA body type when it has none. Hand-assembled
    /// actors have no role installer, so the body type does not mount a second presentation rig.
    /// </summary>
    public static void AddTo(AlleyCat.Character.Character actor)
    {
        if (actor.MotionModel.Length == 0)
        {
            actor.MotionModel = "Female";
        }

        AnimationCatalogue catalogue = new()
        {
            Name = "AnimationCatalogue",
            DefaultLocomotion = "default",
            DefaultIdle = "default",
        };
        catalogue.AddChild(AnimationFixtureVariants.Layer("FixtureBase", AnimationFixtureVariants.Add(AnimationFixtureVariants.CoreProject)));
        actor.AddChild(catalogue);
    }
}
