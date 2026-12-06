using AlleyCat.Character;
using AlleyCat.Control.Locomotion;
using AlleyCat.Core;
using AlleyCat.Core.Content;
using AlleyCat.Core.Installer;
using AlleyCat.Interaction.Hands;
using AlleyCat.Mind.Attention;
using AlleyCat.Mind.Observation;
using AlleyCat.Mind.Perception;
using AlleyCat.Navigation;
using AlleyCat.Rigging;
using AlleyCat.Rigging.Installation;
using AlleyCat.Rigging.Physics;
using AlleyCat.Scene;
using AlleyCat.Speech;
using AlleyCat.Speech.Generation;
using AlleyCat.Speech.Voice;
using AlleyCat.TestFramework;
using AlleyCat.Vision;
using Godot;
using Xunit;
using CharacterHub = AlleyCat.Character.Character;

namespace AlleyCat.IntegrationTests.Characters;

/// <summary>
/// Integration coverage for character hub validation during runtime subsystem installation.
/// </summary>
public sealed partial class CharacterRuntimeSubsystemInstallerValidationIntegrationTests
{
    private static readonly StringName _eyesLibraryName = new("eyes");

    /// <summary>
    /// A concrete hub used as the install target root is accepted without topology discovery.
    /// </summary>
    [Headless]
    [Fact]
    public void ValidateCharacterHub_ActualRootConcreteHub_ReturnsRoot()
    {
        var targetRoot = new CharacterHub { Name = "CharacterRoot" };

        CharacterHub resolved = CharacterRuntimeSubsystemInstaller.ValidateCharacterHub(targetRoot);

        Assert.Same(targetRoot, resolved);
    }

    /// <summary>
    /// Full installation copies template-authored root references to the target and exposes the deterministic capability projection.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_ActualRootConcreteHub_TransfersTemplateAuthoredCapabilityReferences()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        CharacterHub targetRoot = Assert.IsType<CharacterHub>(fixture.TargetRoot, exactMatch: false);
        targetRoot.Id = "target_override_identity";
        const string authoredTargetPath = "user://character-runtime-target-identity-override.tscn";
        var authoredTarget = new CharacterHub { Name = targetRoot.Name, Id = targetRoot.Id };
        var authoredScene = new PackedScene();
        Assert.Equal(Error.Ok, authoredScene.Pack(authoredTarget));
        Assert.Equal(Error.Ok, ResourceSaver.Save(authoredScene, authoredTargetPath));
        targetRoot.SceneFilePath = authoredTargetPath;
        var targetSceneOverrides = TargetSceneOverrides.Discover(targetRoot);

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(
            fixture.CreateContext(targetSceneOverrides));

        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Equal(4, targetRoot.Components.Count);
        Assert.Same(fixture.TargetEyes, targetRoot.Components[0]);
        Assert.Same(fixture.TargetVoice, targetRoot.Components[1]);
        ICharacter character = targetRoot;
        Assert.False(character.TryGetComponent<INavigation>(out _));
        Assert.Same(fixture.TargetEyes, character.RequireVision());
        Assert.Same(fixture.TargetVoice, character.RequireVoice());
        Assert.Same(fixture.TargetLeftHand, character.RequireHand(LimbSide.Left));
        Assert.Same(fixture.TargetRightHand, character.RequireHand(LimbSide.Right));
        Assert.False(targetRoot.TryGetComponent<ILocomotion>(out _));
        Assert.Equal("voice", fixture.TargetVoice!.Type);
        Assert.Equal("target_override_identity", fixture.TargetVoice!.Id);
        Assert.Equal("voice:target_override_identity", fixture.TargetVoice.FullId);
        AssertGeneratedEyeFilters(fixture.TargetAnimationTree!);
        Assert.NotSame(fixture.OriginalAnimationTreeRoot, fixture.TargetAnimationTree!.TreeRoot);
        Assert.Equal(Error.Ok, DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(authoredTargetPath)));
    }

    /// <summary>
    /// Generated character installation replaces template reference-female eye filters with imported track targets.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_GeneratedCharacterEyeTracks_RebasesAnimationTreeEyeFilters()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        AssertGeneratedEyeFilters(fixture.TargetAnimationTree!);
    }

    /// <summary>Required eye animations must contain at least one declared blend-shape track.</summary>
    [Headless]
    [Fact]
    public void Install_EmptyRequiredEyeAnimation_FailsValidation()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        fixture.ReplaceEyeAnimation(EyesAnimationTreePaths.VerticalLookAnimationName, new Animation());

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.False(result.Succeeded);
        Assert.Contains("at least one blend-shape track", string.Join('\n', result.Errors), StringComparison.Ordinal);
        Assert.Contains(EyesAnimationTreePaths.VerticalLookAnimationName, string.Join('\n', result.Errors), StringComparison.Ordinal);
    }

    /// <summary>Blink validation requires independently declared targets for both eyelids.</summary>
    [Headless]
    [Fact]
    public void Install_BlinkAnimationMissingOneEye_FailsValidation()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        fixture.ReplaceEyeAnimation(
            EyesAnimationTreePaths.BlinkAnimationName,
            fixture.CreateEyeBlendShapeAnimation(EyesAnimationTreePaths.EyeBlinkLeftBlendShapeName));

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.False(result.Succeeded);
        Assert.Contains(EyesAnimationTreePaths.EyeBlinkRightBlendShapeName, string.Join('\n', result.Errors), StringComparison.Ordinal);
    }

    /// <summary>Horizontal look validation rejects a blend-shape track outside its declared axis family.</summary>
    [Headless]
    [Fact]
    public void Install_LookAnimationWithoutAxisTrack_FailsValidation()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        fixture.ReplaceEyeAnimation(
            EyesAnimationTreePaths.HorizontalLookAnimationName,
            fixture.CreateEyeBlendShapeAnimation(EyesAnimationTreePaths.EyeBlinkLeftBlendShapeName));

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.False(result.Succeeded);
        Assert.Contains("horizontal look blend-shape track", string.Join('\n', result.Errors), StringComparison.Ordinal);
    }

    /// <summary>Required eye animation tracks may not use a non-blend-shape track type.</summary>
    [Headless]
    [Fact]
    public void Install_NonBlendShapeEyeTrack_FailsValidation()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        Animation animation = new();
        int trackIndex = animation.AddTrack(Animation.TrackType.Value);
        animation.TrackSetPath(trackIndex, new NodePath("Face:position"));
        fixture.ReplaceEyeAnimation(EyesAnimationTreePaths.VerticalLookAnimationName, animation);

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.False(result.Succeeded);
        Assert.Contains("only blend-shape tracks", string.Join('\n', result.Errors), StringComparison.Ordinal);
    }

    /// <summary>Installer refreshes retain a target-owned speech style override without role-content assumptions.</summary>
    [Headless]
    [Fact]
    public void Install_TargetSpeechStyleOverride_SurvivesRepeatedInstallation()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();

        SceneInstallationResult first = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());
        SceneInstallationResult second = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.True(first.Succeeded, string.Join('\n', first.Errors));
        Assert.True(second.Succeeded, string.Join('\n', second.Errors));
        Assert.Equal("fixture_style", fixture.TargetSpeechGenerator!.VoiceOverride);
    }

    /// <summary>
    /// An invalid non-empty target cue array falls back to the valid template cue and publishes its rebased target instance.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_NullTargetAuthoredVisualCue_UsesAndPublishesRebasedTemplateCue()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        CharacterHub targetCharacter = Assert.IsType<CharacterHub>(fixture.TargetRoot, exactMatch: false);
        var templateCue = new StaticVisualCue { Name = "BodyCue", ID = "body", Description = "Template cue." };
        var targetCue = new StaticVisualCue { Name = "BodyCue", ID = "body", Description = "Rebased cue." };
        fixture.TemplateCharacter.AddChild(templateCue);
        targetCharacter.AddChild(targetCue);
        fixture.TemplateCharacter.AuthoredVisualCues = [templateCue];
        targetCharacter.AuthoredVisualCues = [null!];

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Same(targetCue, Assert.Single(targetCharacter.AuthoredVisualCues));
        Assert.Same(targetCue, Assert.Single(targetCharacter.VisualCues));
    }

    /// <summary>
    /// A valid target cue remains the published character-specific override of a distinct template cue.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_ValidTargetAuthoredVisualCue_OverridesAndPublishesTemplateCue()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        CharacterHub targetCharacter = Assert.IsType<CharacterHub>(fixture.TargetRoot, exactMatch: false);
        var templateCue = new StaticVisualCue { Name = "BodyCue", ID = "body", Description = "Template cue." };
        var targetCue = new StaticVisualCue { Name = "BodyCue", ID = "body", Description = "Target cue." };
        fixture.TemplateCharacter.AddChild(templateCue);
        targetCharacter.AddChild(targetCue);
        fixture.TemplateCharacter.AuthoredVisualCues = [templateCue];
        targetCharacter.AuthoredVisualCues = [targetCue];

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Same(targetCue, Assert.Single(targetCharacter.AuthoredVisualCues));
        Assert.Same(targetCue, Assert.Single(targetCharacter.VisualCues));
        Assert.NotSame(templateCue, Assert.Single(targetCharacter.VisualCues));
    }

    /// <summary>
    /// Final voice identity follows target-scene precedence and remains unique operational attribution for each NPC.
    /// </summary>
    [Headless]
    [Fact]
    public async Task Install_DistinctFinalCharacterIDs_AssignsDistinctVoicesAndRecognisesCrossNpcSpeech()
    {
        using var firstFixture = RuntimeInstallFixture.CreateWithActualRootHub();
        using var secondFixture = RuntimeInstallFixture.CreateWithActualRootHub();
        CharacterHub first = Assert.IsType<CharacterHub>(firstFixture.TargetRoot, exactMatch: false);
        CharacterHub second = Assert.IsType<CharacterHub>(secondFixture.TargetRoot, exactMatch: false);
        firstFixture.TemplateCharacter.Id = "first_npc";
        secondFixture.TemplateCharacter.Id = "second_npc";

        Assert.True(new CharacterRuntimeSubsystemInstaller().Install(firstFixture.CreateContext()).Succeeded);
        Assert.True(new CharacterRuntimeSubsystemInstaller().Install(secondFixture.CreateContext()).Succeeded);

        Assert.Equal("first_npc", firstFixture.TargetVoice!.Id);
        Assert.Equal("voice", firstFixture.TargetVoice.Type);
        Assert.Equal("voice:first_npc", firstFixture.TargetVoice.FullId);
        Assert.Equal("second_npc", secondFixture.TargetVoice!.Id);
        Assert.Equal("voice", secondFixture.TargetVoice.Type);
        Assert.Equal("voice:second_npc", secondFixture.TargetVoice.FullId);
        Assert.NotEqual(firstFixture.TargetVoice.Id, secondFixture.TargetVoice.Id);

        var perception = new SpeechPerception();
        List<Observation> emissions = [];
        perception.Observed += emissions.Add;

        await perception.PerceiveAsync(
            new SpeechPercept("hello", firstFixture.TargetVoice.Id),
            new PerceptionContext(second, new TestSceneContext([first, second])),
            CancellationToken.None);

        ObservedSpeech speech = Assert.IsType<ObservedSpeech>(Assert.Single(emissions));
        Assert.Equal(((IIdentifiable)first).FullId, speech.ActorId);
        // Both hubs stay outside the scene tree in this fixture, so their transforms are not live and no facing
        // can be resolved: the observation stays undecided with the flat baseline speaker effect.
        Assert.Equal(SpeechAddresseeState.Undecided, speech.GetAddresseeState(new ObservationContext(second)));
        Assert.Empty(speech.Addressees);
        AttentionEffect attentionEffect = Assert.Single(speech.GetAttentionEffects(new ObservationContext(second)));
        Assert.Equal(((IIdentifiable)first).FullId, attentionEffect.SubjectFullId);
        Assert.Equal(0.5f, attentionEffect.Contribution);
    }

    /// <summary>
    /// Invalid template voice identity fails before it can be assigned or exposed on the installed character.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_InvalidTemplateVoiceIdentity_FailsClearlyAtInstallationBoundary()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        fixture.TemplateVoice!.Id = "Elena.wav";

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.False(result.Succeeded);
        string error = Assert.Single(result.Errors);
        Assert.Contains("template voice", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Unicode letter", error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Installation rejects a concrete character hub whose custom identity implementation reports a canonical-looking
    /// FullId for different Type and ID values.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_CharacterWithInconsistentCanonicalLookingFullId_FailsBeforeActivation()
    {
        using var fixture = RuntimeInstallFixture.CreateWithInconsistentFullIdHub();

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        string error = Assert.Single(result.Errors);
        Assert.False(result.Succeeded);
        Assert.Contains("exactly match", error);
        Assert.Contains("char:other_character", error);
    }

    /// <summary>
    /// Non-character roots fail clearly instead of scanning descendants for migration-era hubs.
    /// </summary>
    [Headless]
    [Fact]
    public void ValidateCharacterHub_NonCharacterRoot_ThrowsClearError()
    {
        var root = new Node3D { Name = "Root" };
        root.AddChild(new CharacterHub { Name = "DescendantCharacter" });

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => CharacterRuntimeSubsystemInstaller.ValidateCharacterHub(root));

        Assert.Contains("target root", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(typeof(CharacterHub).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(CharacterBody3D), ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Non-character roots fail through the full installer path before runtime binding can proceed.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_NonCharacterRoot_FailsClearly()
    {
        using var fixture = RuntimeInstallFixture.CreateWithNonCharacterRoot();

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        string error = Assert.Single(result.Errors);
        Assert.False(result.Succeeded);
        Assert.Contains("target root", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(typeof(CharacterHub).FullName!, error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Non-character roots fail before animation/template setup can affect the reported contract error.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_NonCharacterRootWithoutRuntimeSetup_FailsWithCharacterRootError()
    {
        var targetRoot = new Node3D { Name = "NonCharacterRoot" };
        var templateRoot = new Node3D { Name = "Template" };
        var targetSkeleton = new Skeleton3D { Name = "Skeleton" };
        var templateSkeleton = new Skeleton3D { Name = "Skeleton" };
        try
        {
            var context = new RigInstallationContext(
                targetRoot,
                "test.character_runtime_validation",
                templateRoot,
                targetSkeleton,
                templateSkeleton);

            SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(context);

            string error = Assert.Single(result.Errors);
            Assert.False(result.Succeeded);
            Assert.Contains("target root", error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(typeof(CharacterHub).FullName!, error, StringComparison.Ordinal);
        }
        finally
        {
            targetRoot.QueueFree();
            templateRoot.QueueFree();
            targetSkeleton.QueueFree();
            templateSkeleton.QueueFree();
        }
    }

    /// <summary>
    /// Non-character template roots fail before runtime binding can use topology fallbacks.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_NonCharacterTemplateRoot_FailsClearly()
    {
        var targetRoot = new CharacterHub { Name = "CharacterRoot" };
        var templateRoot = new Node3D { Name = "Template" };
        var targetSkeleton = new Skeleton3D { Name = "Skeleton" };
        var templateSkeleton = new Skeleton3D { Name = "Skeleton" };
        try
        {
            var context = new RigInstallationContext(
                targetRoot,
                "test.character_runtime_validation",
                templateRoot,
                targetSkeleton,
                templateSkeleton);

            SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(context);

            string error = Assert.Single(result.Errors);
            Assert.False(result.Succeeded);
            Assert.Contains("template root", error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(typeof(CharacterHub).FullName!, error, StringComparison.Ordinal);
        }
        finally
        {
            targetRoot.QueueFree();
            templateRoot.QueueFree();
            targetSkeleton.QueueFree();
            templateSkeleton.QueueFree();
        }
    }

    /// <summary>
    /// Authoring no eye nodes keeps the default blendshape backend and passes installer validation.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_NeitherEyeNodeAuthoring_KeepsBlendshapeBackend()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Null(fixture.TargetEyes!.LeftEye);
        Assert.Null(fixture.TargetEyes!.RightEye);
    }

    /// <summary>
    /// Authoring both eye nodes selects the transform backend and passes installer validation.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_BothEyeNodesAuthoring_SucceedsWithReferencesRetained()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        Node3D leftEye = CreateEyeNode("LeftEye");
        Node3D rightEye = CreateEyeNode("RightEye");
        fixture.TargetRoot.AddChild(leftEye);
        fixture.TargetRoot.AddChild(rightEye);
        fixture.TargetEyes!.LeftEye = leftEye;
        fixture.TargetEyes!.RightEye = rightEye;

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Same(leftEye, fixture.TargetEyes.LeftEye);
        Assert.Same(rightEye, fixture.TargetEyes.RightEye);
    }

    /// <summary>
    /// A left-only eye pair is rejected before eye behaviour is enabled, with an error naming the unpaired reference.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_LeftEyeOnlyAuthoring_RejectedWithActionablePairError()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        Node3D leftEye = CreateEyeNode("LeftEye");
        fixture.TargetRoot.AddChild(leftEye);
        fixture.TargetEyes!.LeftEye = leftEye;

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        string error = Assert.Single(result.Errors);
        Assert.False(result.Succeeded);
        Assert.Contains(nameof(EyesBehaviour.LeftEye), error, StringComparison.Ordinal);
        Assert.Contains(nameof(EyesBehaviour.RightEye), error, StringComparison.Ordinal);
        Assert.Contains("together", error, StringComparison.Ordinal);
        Assert.Contains($"'{nameof(EyesBehaviour.RightEye)}' is not assigned", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A right-only eye pair is rejected before eye behaviour is enabled, with an error naming the unpaired reference.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_RightEyeOnlyAuthoring_RejectedWithActionablePairError()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        Node3D rightEye = CreateEyeNode("RightEye");
        fixture.TargetRoot.AddChild(rightEye);
        fixture.TargetEyes!.RightEye = rightEye;

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        string error = Assert.Single(result.Errors);
        Assert.False(result.Succeeded);
        Assert.Contains(nameof(EyesBehaviour.LeftEye), error, StringComparison.Ordinal);
        Assert.Contains(nameof(EyesBehaviour.RightEye), error, StringComparison.Ordinal);
        Assert.Contains("together", error, StringComparison.Ordinal);
        Assert.Contains($"'{nameof(EyesBehaviour.LeftEye)}' is not assigned", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Transform-mode authoring still requires the eyes animation library and blink tracks.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_TransformModeWithoutEyeAnimationLibrary_FailsClearly()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        Node3D leftEye = CreateEyeNode("LeftEye");
        Node3D rightEye = CreateEyeNode("RightEye");
        fixture.TargetRoot.AddChild(leftEye);
        fixture.TargetRoot.AddChild(rightEye);
        fixture.TargetEyes!.LeftEye = leftEye;
        fixture.TargetEyes!.RightEye = rightEye;
        AnimationPlayer animationPlayer = fixture.TargetRoot.GetNode<AnimationPlayer>("AnimationPlayer");
        animationPlayer.RemoveAnimationLibrary(_eyesLibraryName);

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        string error = Assert.Single(result.Errors);
        Assert.False(result.Succeeded);
        Assert.Contains(_eyesLibraryName.ToString(), error, StringComparison.Ordinal);
        Assert.Contains("AnimationLibrary", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Transform-mode authoring still requires an assigned eye origin.
    /// </summary>
    [Headless]
    [Fact]
    public void Install_TransformModeWithoutEyeOrigin_FailsClearly()
    {
        using var fixture = RuntimeInstallFixture.CreateWithActualRootHub();
        Node3D leftEye = CreateEyeNode("LeftEye");
        Node3D rightEye = CreateEyeNode("RightEye");
        fixture.TargetRoot.AddChild(leftEye);
        fixture.TargetRoot.AddChild(rightEye);
        fixture.TargetEyes!.LeftEye = leftEye;
        fixture.TargetEyes!.RightEye = rightEye;
        fixture.TargetEyes!.EyeOrigin = null;

        SceneInstallationResult result = new CharacterRuntimeSubsystemInstaller().Install(fixture.CreateContext());

        string error = Assert.Single(result.Errors);
        Assert.False(result.Succeeded);
        Assert.Contains(nameof(EyesBehaviour.EyeOrigin), error, StringComparison.Ordinal);
    }

    private static Node3D CreateEyeNode(string name)
        => new()
        {
            Name = name,
        };

    private static void AssertGeneratedEyeFilters(AnimationTree animationTree)
    {
        AnimationNodeBlendTree root = Assert.IsType<AnimationNodeBlendTree>(animationTree.TreeRoot, exactMatch: false);
        AssertOnlyFilters(
            root,
            EyesAnimationTreePaths.BlinkOneShotNode,
            new NodePath("Face:eyeBlinkLeft"),
            new NodePath("Face:eyeBlinkRight"));
        AssertOnlyFilters(
            root,
            EyesAnimationTreePaths.HorizontalLookBlendNode,
            new NodePath("Face:eyeLookInLeft"));
        AssertOnlyFilters(
            root,
            EyesAnimationTreePaths.VerticalLookBlendNode,
            new NodePath("Face:eyeLookUpLeft"));
    }

    private static void AssertOnlyFilters(AnimationNodeBlendTree root, string nodeName, params NodePath[] expectedFilters)
    {
        AnimationNode node = Assert.IsType<AnimationNode>(root.GetNode(nodeName), exactMatch: false);
        Assert.True(node.FilterEnabled);

        Godot.Collections.Array actualFilters = node.Get("filters").AsGodotArray();
        Assert.Equal(expectedFilters.Length, actualFilters.Count);
        foreach (NodePath filterPath in expectedFilters)
        {
            Assert.True(node.IsPathFiltered(filterPath), $"Expected {nodeName} to filter {filterPath}.");
        }

        Assert.False(
            node.IsPathFiltered(new NodePath("GeneralSkeleton/Female_body:eyeBlinkLeft")),
            $"Expected {nodeName} to remove stale reference-female filters.");
    }

    private sealed class RuntimeInstallFixture : IDisposable
    {
        private readonly Node3D _templateRoot;
        private readonly Skeleton3D _targetSkeleton;
        private readonly Skeleton3D _templateSkeleton;
        private readonly MeshInstance3D _faceMesh;

        private RuntimeInstallFixture(
            Node3D targetRoot,
            Node3D templateRoot,
            Skeleton3D targetSkeleton,
            Skeleton3D templateSkeleton,
            MeshInstance3D faceMesh)
        {
            TargetRoot = targetRoot;
            _templateRoot = templateRoot;
            _targetSkeleton = targetSkeleton;
            _templateSkeleton = templateSkeleton;
            _faceMesh = faceMesh;
        }

        public Node3D TargetRoot
        {
            get;
        }

        public CharacterHub TemplateCharacter => Assert.IsType<CharacterHub>(_templateRoot, exactMatch: false);

        public AnimationTree? TargetAnimationTree
        {
            get; private init;
        }

        public AnimationNodeBlendTree? OriginalAnimationTreeRoot
        {
            get; private init;
        }

        public EyesBehaviour? TargetEyes
        {
            get; private init;
        }

        public IVoice? TargetVoice
        {
            get; private init;
        }

        public IVoice? TemplateVoice
        {
            get; private init;
        }

        public HandPoseBehaviour? TargetLeftHand
        {
            get; private init;
        }

        public HandPoseBehaviour? TargetRightHand
        {
            get; private init;
        }
        public AnimationLibrary? EyeAnimationLibrary
        {
            get; private set;
        }
        public SupertonicSpeechGenerator? TargetSpeechGenerator
        {
            get; private init;
        }

        public static RuntimeInstallFixture CreateWithActualRootHub()
        {
            var targetRoot = new CharacterHub { Name = "CharacterRoot", Id = "target_character" };
            return Create(targetRoot);
        }

        public static RuntimeInstallFixture CreateWithInconsistentFullIdHub()
        {
            var targetRoot = new InconsistentFullIdCharacter
            {
                Name = "CharacterRoot",
                Id = "target_character",
            };
            return Create(targetRoot);
        }

        public static RuntimeInstallFixture CreateWithNonCharacterRoot()
        {
            var targetRoot = new Node3D { Name = "NonCharacterRoot" };
            return Create(targetRoot);
        }

        private static RuntimeInstallFixture Create(Node3D targetRoot)
        {
            var animationTree = new AnimationTree
            {
                Name = "AnimationTree",
                TreeRoot = CreateHandPoseBlendTree(),
            };
            var originalAnimationTreeRoot = (AnimationNodeBlendTree)animationTree.TreeRoot;
            targetRoot.AddChild(animationTree);

            var animationPlayer = new AnimationPlayer { Name = "AnimationPlayer" };
            targetRoot.AddChild(animationPlayer);

            var modelRoot = new Node3D { Name = "Model" };
            targetRoot.AddChild(modelRoot);

            var targetSkeleton = new Skeleton3D { Name = "Skeleton" };
            modelRoot.AddChild(targetSkeleton);

            var faceMesh = new MeshInstance3D
            {
                Name = "Face",
                Mesh = CreateArrayMeshWithBlendShapes(),
            };
            modelRoot.AddChild(faceMesh);

            var templateRoot = new CharacterHub { Name = "Template", Id = "template_character" };
            var templateSkeleton = new Skeleton3D { Name = "Skeleton" };
            templateRoot.AddChild(templateSkeleton);

            RuntimeInstallFixture fixture = new(
                targetRoot,
                templateRoot,
                targetSkeleton,
                templateSkeleton,
                faceMesh);

            if (targetRoot is CharacterHub targetCharacter)
            {
                CapabilityNodes targetCapabilities = AddCapabilityNodes(targetCharacter, animationTree, "target");
                CapabilityNodes templateCapabilities = AddCapabilityNodes(templateRoot, animationTree, "template");
                var targetSpeechGenerator = new SupertonicSpeechGenerator
                {
                    Name = "SpeechGenerator",
                    VoiceOverride = "fixture_style",
                };
                targetCapabilities.Voice.AddChild(targetSpeechGenerator);

                targetCharacter.Eyes = new EyesBehaviour { Name = "StaleEyes" };
                targetCharacter.Voice = new TestVoice { Name = "StaleVoice", Id = "stale_voice" };
                targetCharacter.LeftHand = new HandPoseBehaviour { Name = "StaleLeftHand", Side = LimbSide.Left };
                targetCharacter.RightHand = new HandPoseBehaviour { Name = "StaleRightHand", Side = LimbSide.Right };

                templateRoot.Eyes = templateCapabilities.Eyes;
                templateRoot.Voice = templateCapabilities.Voice;
                templateRoot.LeftHand = templateCapabilities.LeftHand;
                templateRoot.RightHand = templateCapabilities.RightHand;

                fixture = new RuntimeInstallFixture(
                    targetRoot,
                    templateRoot,
                    targetSkeleton,
                    templateSkeleton,
                    faceMesh)
                {
                    TargetAnimationTree = animationTree,
                    OriginalAnimationTreeRoot = originalAnimationTreeRoot,
                    TargetEyes = targetCapabilities.Eyes,
                    TargetVoice = targetCapabilities.Voice,
                    TemplateVoice = templateCapabilities.Voice,
                    TargetLeftHand = targetCapabilities.LeftHand,
                    TargetRightHand = targetCapabilities.RightHand,
                    TargetSpeechGenerator = targetSpeechGenerator,
                };
            }

            var eyeAnimationLibrary = new AnimationLibrary();
            _ = eyeAnimationLibrary.AddAnimation(
                StripEyesLibraryPrefix(EyesAnimationTreePaths.BlinkAnimationName),
                fixture.CreateBlendShapeAnimation(
                    EyesAnimationTreePaths.EyeBlinkLeftBlendShapeName,
                    EyesAnimationTreePaths.EyeBlinkRightBlendShapeName));
            _ = eyeAnimationLibrary.AddAnimation(
                StripEyesLibraryPrefix(EyesAnimationTreePaths.HorizontalLookAnimationName),
                fixture.CreateBlendShapeAnimation(EyesAnimationTreePaths.EyeLookInLeftBlendShapeName));
            _ = eyeAnimationLibrary.AddAnimation(
                StripEyesLibraryPrefix(EyesAnimationTreePaths.VerticalLookAnimationName),
                fixture.CreateBlendShapeAnimation(EyesAnimationTreePaths.EyeLookUpLeftBlendShapeName));
            _ = animationPlayer.AddAnimationLibrary(_eyesLibraryName, eyeAnimationLibrary);
            fixture.EyeAnimationLibrary = eyeAnimationLibrary;

            return fixture;
        }

        public Animation CreateEyeBlendShapeAnimation(params string[] blendShapeNames)
            => CreateBlendShapeAnimation(blendShapeNames);

        public void ReplaceEyeAnimation(string animationName, Animation animation)
        {
            AnimationLibrary library = EyeAnimationLibrary
                ?? throw new InvalidOperationException("Expected the fixture to initialise an eye animation library.");
            StringName libraryAnimationName = StripEyesLibraryPrefix(animationName);
            library.RemoveAnimation(libraryAnimationName);
            Assert.Equal(Error.Ok, library.AddAnimation(libraryAnimationName, animation));
        }

        public RigInstallationContext CreateContext(TargetSceneOverrides? targetSceneOverrides = null)
            => new(
                TargetRoot,
                "test.character_runtime_validation",
                _templateRoot,
                _targetSkeleton,
                _templateSkeleton,
                targetSceneOverrides: targetSceneOverrides);

        public void Dispose()
        {
            TargetRoot.QueueFree();
            _templateRoot.QueueFree();
        }

        private Animation CreateBlendShapeAnimation(params string[] blendShapeNames)
        {
            var animation = new Animation();
            foreach (string blendShapeName in blendShapeNames)
            {
                int trackIndex = animation.AddTrack(Animation.TrackType.BlendShape);
                animation.TrackSetPath(trackIndex, new NodePath($"{_faceMesh.Name}:{blendShapeName}"));
                _ = animation.BlendShapeTrackInsertKey(trackIndex, 0.0, 0.0f);
            }

            return animation;
        }

        private static ArrayMesh CreateArrayMeshWithBlendShapes()
        {
            var mesh = new ArrayMesh();
            foreach (string blendShapeName in EyesAnimationTreePaths.EyeBlendShapeNames)
            {
                mesh.AddBlendShape(blendShapeName);
            }

            return mesh;
        }

        private static AnimationNodeBlendTree CreateHandPoseBlendTree()
        {
            var tree = new AnimationNodeBlendTree();
            var blink = new AnimationNodeOneShot();
            var horizontal = new AnimationNodeBlend2();
            var vertical = new AnimationNodeBlend2();
            blink.SetFilterPath(new NodePath("GeneralSkeleton/Female_body:eyeBlinkLeft"), true);
            horizontal.SetFilterPath(new NodePath("GeneralSkeleton/Female_body:eyeLookInLeft"), true);
            vertical.SetFilterPath(new NodePath("GeneralSkeleton/Female_body:eyeLookUpLeft"), true);
            tree.AddNode(EyesAnimationTreePaths.BlinkOneShotNode, blink);
            tree.AddNode(EyesAnimationTreePaths.HorizontalLookBlendNode, horizontal);
            tree.AddNode(EyesAnimationTreePaths.VerticalLookBlendNode, vertical);
            tree.AddNode(HandPoseAnimationTreePaths.LeftHandPoseNode, new AnimationNodeAnimation());
            tree.AddNode(HandPoseAnimationTreePaths.RightHandPoseNode, new AnimationNodeAnimation());
            tree.AddNode(HandPoseAnimationTreePaths.LeftHandBlendNode, new AnimationNodeBlend2());
            tree.AddNode(HandPoseAnimationTreePaths.RightHandBlendNode, new AnimationNodeBlend2());
            return tree;
        }

        private static StringName StripEyesLibraryPrefix(string animationName)
            => new(animationName[(_eyesLibraryName.ToString().Length + 1)..]);

        private static CapabilityNodes AddCapabilityNodes(CharacterHub root, AnimationTree animationTree, string prefix)
        {
            var eyeOrigin = new Node3D { Name = $"{prefix}_EyeOrigin" };
            var leftTarget = new Node3D { Name = $"{prefix}_LeftTarget" };
            var rightTarget = new Node3D { Name = $"{prefix}_RightTarget" };
            var leftAttachment = new BoneAttachment3D { Name = $"{prefix}_LeftAttachment" };
            var rightAttachment = new BoneAttachment3D { Name = $"{prefix}_RightAttachment" };
            var leftCollision = new StaticBody3D { Name = $"{prefix}_LeftCollision" };
            var rightCollision = new StaticBody3D { Name = $"{prefix}_RightCollision" };
            var physicalRig = new DynamicPhysicalRig { Name = $"{prefix}_PhysicalRig" };
            root.AddChild(eyeOrigin);
            root.AddChild(leftTarget);
            root.AddChild(rightTarget);
            root.AddChild(leftAttachment);
            root.AddChild(rightAttachment);
            root.AddChild(leftCollision);
            root.AddChild(rightCollision);
            root.AddChild(physicalRig);

            var eyes = new EyesBehaviour
            {
                Name = "Eyes",
                AnimationTree = animationTree,
                EyeOrigin = eyeOrigin,
            };
            var voice = new TestVoice { Name = "Voice", Id = "voice" };
            var leftHand = new HandPoseBehaviour
            {
                Name = "LeftHand",
                Side = LimbSide.Left,
                AnimationTree = animationTree,
                HandTargetNode = leftTarget,
                HandBoneAttachment = leftAttachment,
                HeldCollisionTarget = leftCollision,
                PhysicalRig = physicalRig,
            };
            var rightHand = new HandPoseBehaviour
            {
                Name = "RightHand",
                Side = LimbSide.Right,
                AnimationTree = animationTree,
                HandTargetNode = rightTarget,
                HandBoneAttachment = rightAttachment,
                HeldCollisionTarget = rightCollision,
                PhysicalRig = physicalRig,
            };
            root.AddChild(eyes);
            root.AddChild(voice);
            root.AddChild(leftHand);
            root.AddChild(rightHand);
            return new CapabilityNodes(eyes, voice, leftHand, rightHand);
        }

        private sealed record CapabilityNodes(
            EyesBehaviour Eyes,
            TestVoice Voice,
            HandPoseBehaviour LeftHand,
            HandPoseBehaviour RightHand);

        private sealed partial class TestVoice : Voice
        {
            public override void Speak(string speech)
            {
            }
        }
    }

    private sealed partial class InconsistentFullIdCharacter : CharacterHub, IIdentifiable
    {
        string IIdentifiable.FullId => "char:other_character";
    }

    private sealed class TestSceneContext(IReadOnlyCollection<ICharacter> characters) : ISceneContext
    {
        public ICharacter Player => throw new InvalidOperationException(
            "Scene context contains no player character. Scene authoring guarantees the player is present.");

        public IReadOnlyCollection<ICharacter> Characters => characters;

        public ContentContext Content => ContentContext.Default;

        public IIdentifiable? Find(string fullId) => null;

        public IIdentifiable Resolve(string fullId) => throw new InvalidOperationException();
    }
}
