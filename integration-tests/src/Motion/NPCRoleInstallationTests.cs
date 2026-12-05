using AlleyCat.Animations;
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

    /// <summary>Independent default override and clear survive real template installation without changing entries.</summary>
    [Fact]
    public Task TemplateChainVariantDefaults_SurviveInstallation()
        => CheckInstallation("res://tests/animation/catalogue/chain/chain_npc.tscn", catalogueCheck: catalogue =>
        {
            Assert.Equal(("slump", ""), (catalogue.DefaultIdle, catalogue.DefaultLocomotion));
            Assert.Equal(["BaseVariants", "LocalVariants"],
                catalogue.GetChildren().OfType<AnimationVariantLayer>().Select(layer => layer.Name.ToString()));
            Assert.Equal(["idle/default_female", "idle/sad", "locomotion/default_female", "idle/slump"],
                catalogue.Entries.Select(entry => $"{entry.Category.ToName()}/{entry.ID}"));
            Assert.Equal("slump", catalogue.Idle.Effective.ID);
            Assert.Equal("default_female", catalogue.Locomotion.Effective.ID);
            catalogue.Idle.Preference = "sad";
            Assert.Equal("sad", catalogue.Idle.Effective.ID);
            Assert.Equal("default_female", catalogue.Locomotion.Effective.ID);
        });

    // Reference NPC templates: base declares the locomotion default and the NPC role the idle default.
    private static void AssertReferenceCatalogue(AnimationCatalogue catalogue) =>
        AssertReferenceCatalogue(catalogue, "default_female");

    private static void AssertMaleCatalogue(AnimationCatalogue catalogue) =>
        AssertReferenceCatalogue(catalogue, "default_male");

    private static void AssertReferenceCatalogue(AnimationCatalogue catalogue, string locomotion)
    {
        Assert.Equal(("sad", locomotion), (catalogue.DefaultIdle, catalogue.DefaultLocomotion));
        Assert.Equal("sad", catalogue.Idle.Effective.ID);
        Assert.Equal(locomotion, catalogue.Locomotion.Effective.ID);
    }

    private static async Task CheckInstallation(string scene, bool rename = false, bool renameModel = false, Action<AnimationCatalogue>? catalogueCheck = null)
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
