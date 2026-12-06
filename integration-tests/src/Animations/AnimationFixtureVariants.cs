using AlleyCat.Animations;
using AlleyCat.Core.Content;
using AlleyCat.Rigging.Installation;
using Godot;
using Microsoft.Extensions.Logging;
using CharacterHub = AlleyCat.Character.Character;

namespace AlleyCat.IntegrationTests.Animations;

/// <summary>
/// Repository-owned animation fixtures (ANIM-003 variant format, Installed Fixture): the core project and a fixture
/// content pack whose project provides <c>idle/slump</c>, a replacement <c>idle/default</c>, the male-only
/// <c>idle/brood</c> and <c>locomotion/stroll</c>.
/// </summary>
internal static class AnimationFixtureVariants
{
    public const string CoreProject = "res://assets/animations/animations.blend";

    public const string PackRoot = "res://tests/animation/catalogue/fixture_pack/";

    public const string PackProject = PackRoot + "animations/animations.blend";

    /// <summary>Base-owned test declaration file, for operations authored in base content.</summary>
    public const string BaseDeclaration = "res://tests/animation/catalogue/chain/chain_template.tscn";

    /// <summary>Pack-owned declaration file, for operations authored in the fixture pack.</summary>
    public const string PackDeclaration = PackRoot + "pack_template.tscn";

    /// <summary>The fixture pack as an explicitly injected content context.</summary>
    public static ContentContext Pack { get; } = new("anim_fixture_pack", PackRoot);

    public static AnimationVariantLayer Layer(string name, params AnimationVariantOperation[] operations)
        => new()
        {
            Name = name,
            Operations = operations
        };

    public static AnimationVariantOperation Add(string project, string category = "", string id = "", string declaration = BaseDeclaration)
        => Operation(AnimationVariantOperation.Action.Add, category, id, project, declaration);

    public static AnimationVariantOperation Operation(AnimationVariantOperation.Action kind,
        string category = "", string id = "", string project = "", string declaration = BaseDeclaration)
        => new()
        {
            Kind = kind,
            Category = category,
            EntryID = id,
            Project = project,
            ResourcePath = $"{declaration}::Fixture_{Guid.NewGuid():N}"
        };

    /// <summary>Pack-owned alternates: the fixture idle <c>slump</c> and gait <c>stroll</c>.</summary>
    public static AnimationVariantLayer Alternates()
        => Layer("TestVariants",
            Add(PackProject, "idle", "slump", PackDeclaration),
            Add(PackProject, "locomotion", "stroll", PackDeclaration));

    /// <summary>
    /// Builds an installed character's catalogue with the fixture pack as active content, before navigation first
    /// uses it. The template chain, installer and body type are the character's own.
    /// </summary>
    public static void BuildWithPack(CharacterHub actor, ILogger logger)
    {
        var catalogue = AnimationCatalogue.RequireFor(actor);
        RigRoleTemplateSceneInstaller? installer = actor.GetNodeOrNull<RigRoleTemplateSceneInstaller>("NPCCharacterInstaller")
            ?? actor.GetNodeOrNull<RigRoleTemplateSceneInstaller>("PlayerCharacterInstaller");
        catalogue.Build(AnimationCatalogue.BodyOf(actor), actor.RequireMotionTarget().GetParent() is RetargetModifier3D,
            Pack, logger, installer?.Template);
    }
}
