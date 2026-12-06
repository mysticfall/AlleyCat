using AlleyCat.Animations;
using AlleyCat.IntegrationTests.Animations;
using AlleyCat.IntegrationTests.Support;
using AlleyCat.Navigation;
using AlleyCat.Rigging.Installation;
using AlleyCat.Rigging.Physics;
using Godot;
using Xunit;
using CharacterHub = AlleyCat.Character.Character;

namespace AlleyCat.IntegrationTests.Motion;

/// <summary>Exercise the packed targets through automatic role installation, not just template instantiation.</summary>
public sealed class NPCRoleInstallationTests : IDisposable
{
    // Nothing here depends on generated motion: keep every MotionBricks node in this fixture native-free.
    private readonly NativeFreeMotion _nativeFreeMotion = NativeFreeMotion.Install(TestUtils.GetSceneTree());

    /// <inheritdoc />
    public void Dispose() => _nativeFreeMotion.Dispose();

    private const string ReferenceMaleNPC = "res://assets/characters/reference/vadim_npc.tscn";

    /// <summary>Positive control for the original female role.</summary>
    [Fact]
    public Task ReferenceFemale_InstallsBoundNavigation()
        => CheckInstallation("res://assets/characters/reference/ally_npc.tscn");

    /// <summary>The male role must publish the real installed driver too.</summary>
    [Fact]
    public Task ReferenceMale_InstallsBoundNavigation()
        => CheckInstallation(ReferenceMaleNPC, catalogueCheck: AssertMaleCatalogue);

    /// <summary>
    /// A model node name that differs from the template's, with actor-authored nodes under the skeleton, must not
    /// redirect or disable the mount.
    /// </summary>
    [Fact]
    public Task RenamedModelNPC_InstallsOnOriginalSkeleton() => CheckInstallation(ReferenceMaleNPC, renameModel: true, catalogueCheck: AssertMaleCatalogue);

    /// <summary>Changing just the root name must not change any binding.</summary>
    [Fact]
    public Task RenamedRootNPC_InstallsOnOriginalSkeleton() => CheckInstallation(ReferenceMaleNPC, rename: true, catalogueCheck: AssertMaleCatalogue);

    /// <summary>
    /// A cleared idle default and an inherited-entry replacement in a base-owned test template survive real template
    /// installation: the replacement moves to the end and the idle resolves through the fallback.
    /// </summary>
    [Fact]
    public Task TemplateChainVariantDefaults_SurviveInstallation()
        => CheckInstallation("res://tests/animation/catalogue/chain/chain_npc.tscn", catalogueCheck: catalogue =>
        {
            Assert.Equal(("", "default"), (catalogue.DefaultIdle, catalogue.DefaultLocomotion));
            Assert.Equal(["BaseVariants", "LocalVariants"],
                catalogue.GetChildren().OfType<AnimationVariantLayer>().Select(layer => layer.Name.ToString()));
            Assert.Equal(["locomotion/default", "idle/default"], catalogue.Entries.Select(entry => $"{entry.Category.ToName()}/{entry.ID}"));
            Assert.Equal("default", catalogue.Idle.Effective.ID);
            Assert.Equal(AnimationFixtureVariants.CoreProject, catalogue.Idle.Effective.ProjectPath);
            Assert.Equal("default", catalogue.Locomotion.Effective.ID);
        });

    /// <summary>
    /// ANIM-003 VAR-AC-002 with an injected pack context: a pack-owned derived template installed through the real
    /// role installer adds a pack idle and replaces the inherited idle with the pack's entry of the same key, both
    /// bound to the pack project, while the inherited gait still binds the core project.
    /// </summary>
    [Fact]
    public Task PackTemplateVariants_ResolveInsideThePackAfterInstallation()
        => CheckInstallation("res://tests/animation/catalogue/fixture_pack/pack_npc.tscn", pack: true, catalogueCheck: catalogue =>
        {
            Assert.Equal(("slump", "default"), (catalogue.DefaultIdle, catalogue.DefaultLocomotion));
            Assert.Equal(["BaseVariants", "PackVariants"],
                catalogue.GetChildren().OfType<AnimationVariantLayer>().Select(layer => layer.Name.ToString()));
            Assert.Equal(["locomotion/default", "idle/slump", "idle/default"],
                catalogue.Entries.Select(entry => $"{entry.Category.ToName()}/{entry.ID}"));
            foreach (string id in new[] { "slump", "default" })
            {
                AnimationEntry idle = Assert.Single(catalogue.Entries, entry => (entry.Category, entry.ID) == (AnimationCategory.Idle, id));
                Assert.Equal((AnimationFixtureVariants.Pack.ContentID, AnimationFixtureVariants.PackProject), (idle.OwnerID, idle.ProjectPath));
            }

            AnimationEntry gait = catalogue.Locomotion.Effective;
            Assert.Equal(("default", "default", AnimationFixtureVariants.CoreProject), (gait.ID, gait.OwnerID, gait.ProjectPath));
            Assert.Equal("slump", catalogue.Idle.Effective.ID);
        });

    // Reference NPC templates inherit the base template's defaults.
    private static void AssertMaleCatalogue(AnimationCatalogue catalogue) =>
        AssertReferenceCatalogue(catalogue, AnimationBody.Male);

    private static void AssertReferenceCatalogue(AnimationCatalogue catalogue) =>
        AssertReferenceCatalogue(catalogue, AnimationBody.Female);

    private static void AssertReferenceCatalogue(AnimationCatalogue catalogue, AnimationBody body)
    {
        Assert.Equal(("default", "default"), (catalogue.DefaultIdle, catalogue.DefaultLocomotion));
        Assert.Equal(body, catalogue.Body);
        Assert.Equal("default", catalogue.Idle.Effective.ID);
        Assert.Equal("default", catalogue.Locomotion.Effective.ID);
    }

    private static async Task CheckInstallation(
        string scene,
        bool rename = false,
        bool renameModel = false,
        Action<AnimationCatalogue>? catalogueCheck = null,
        bool pack = false)
    {
        SceneTree tree = TestUtils.GetSceneTree();
        var viewport = new SubViewport { OwnWorld3D = true };
        MotionBricksNavigation? installed = null;
        tree.Root.AddChild(viewport);
        try
        {
            Rid map = viewport.FindWorld3D().NavigationMap;
            using var mesh = new NavigationMesh
            {
                Vertices = [new(-4, 0, -4), new(4, 0, -4), new(4, 0, 4), new(-4, 0, 4)]
            };
            mesh.AddPolygon([0, 1, 2, 3]);
            var region = new NavigationRegion3D { NavigationMesh = mesh };
            NavigationServer3D.MapSetUseAsyncIterations(map, false);
            NavigationServer3D.RegionSetUseAsyncIterations(region.GetRid(), false);
            viewport.AddChild(region);
            await TestUtils.WaitForPhysicsFramesAsync(tree, 2);
            Assert.NotEmpty(NavigationServer3D.MapGetPath(map, Vector3.Zero, Vector3.Forward, true));

            CharacterHub actor = TestUtils.LoadPackedScene(scene).Instantiate<CharacterHub>();
            Skeleton3D skeleton = Assert.IsType<Skeleton3D>(Assert.Single(actor.FindChildren("*", "Skeleton3D", owned: false)));
            Node model = skeleton.GetParent();
            string identity = actor.Id;
            RigRoleTemplateSceneInstaller installer = actor.GetNode<RigRoleTemplateSceneInstaller>("NPCCharacterInstaller");
            BodyColliderProfile? profile = installer.ColliderProfile;
            Node3D? eyes = null;
            if (renameModel)
            {
                // The template addresses the model as "Male"; an actor model under another name, carrying its own
                // skeleton attachments, must still receive the mount on its original skeleton.
                Assert.NotEqual("InstallationProbeModel", model.Name.ToString());
                model.Name = "InstallationProbeModel";
                var attachment = new BoneAttachment3D { Name = "BoneAttachment3D", BoneName = "Head" };
                eyes = new Node3D { Name = "Eyes", Visible = false };
                attachment.AddChild(eyes);
                skeleton.AddChild(attachment);
            }

            if (rename)
            {
                actor.Name = "InstallationProbeRoot";
            }
            if (pack)
            {
                // Runs after installation and before navigation's deferred initialisation first uses the catalogue.
                actor.Ready += () => Callable.From(() => AnimationFixtureVariants.BuildWithPack(actor,
                    Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).CallDeferred();
            }
            viewport.AddChild(actor);
            Assert.True(actor.IsNodeReady());
            await TestUtils.WaitForNextFrameAsync(tree);
            await TestUtils.WaitForNextPhysicsFrameAsync(tree);

            Assert.Same(skeleton, model.GetNode("SOMA/Native/GeneralSkeleton"));
            _ = Assert.IsType<RetargetModifier3D>(skeleton.GetParent());
            _ = Assert.IsType<Skeleton3D>(skeleton.GetParent().GetParent());
            MotionBricksNavigation navigation = Assert.IsType<MotionBricksNavigation>(actor.Navigation);
            installed = navigation;
            Assert.Same(navigation, Assert.Single(actor.GetChildren().OfType<NavigationBase>()));
            Assert.Equal(identity, actor.Id);
            (catalogueCheck ?? AssertReferenceCatalogue)(AnimationCatalogue.RequireFor(actor));
            Assert.Same(profile, installer.ColliderProfile);
            if (renameModel)
            {
                Assert.Equal("InstallationProbeModel", model.Name.ToString());
                Assert.NotNull(eyes);
                Assert.Same(eyes, skeleton.GetNode("BoneAttachment3D/Eyes"));
                Assert.False(eyes.Visible);
            }
            Assert.Equal(NavigationDestinationResult.Accepted,
                navigation.SetDestination(new Transform3D(Basis.Identity, Vector3.Forward)));
            await TestUtils.WaitForNextPhysicsFrameAsync(tree);
            Assert.Equal(string.Empty, navigation.Failure);
            Assert.True(navigation.SamplesRecorded > 0);
        }
        finally
        {
            Task? worker = installed?.WorkerCompletion;
            viewport.Free();
            if (worker is not null)
            {
                await worker.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
    }
}
