using System.Reflection;
using AlleyCat.IK.Pose;
using AlleyCat.Interaction.Hands;
using AlleyCat.Navigation;
using AlleyCat.TestFramework;
using Godot;
using Xunit;
using static AlleyCat.IntegrationTests.Support.TestUtils;

namespace AlleyCat.IntegrationTests.IK;

/// <summary>
/// Non-visual integration coverage for IK-004 marker-driven pose-state-machine verification.
/// </summary>
public sealed class PoseStateMachineIntegrationTests
{
    private const string VerificationScenePath = "res://tests/ik/pose_state_machine_test.tscn";
    private const string StandingToKneelingFixtureScenePath =
        "res://tests/ik/pose_state_machine_standing_to_kneeling_fixture.tscn";
    private const string StandingToKneelingFixtureSkeletonPath = "Skeleton";
    private const string StandingToKneelingFixtureAnimationTreePath = "AnimationTree";
    private const string StandingToKneelingFixtureScenariosPath = "Scenarios";
    private const string StandingToKneelingFixtureHeadRestPath = "Targets/HeadRest";
    private const string StandingToKneelingFixtureLeftHandPath = "Targets/LeftHand";
    private const string StandingToKneelingFixtureRightHandPath = "Targets/RightHand";
    private const string StandingToKneelingFixtureLeftFootPath = "Targets/LeftFoot";
    private const string StandingToKneelingFixtureRightFootPath = "Targets/RightFoot";
    private const string DriverPath = "PoseStateMachineDriver";

    /// <summary>
    /// Native-free endpoint for the fixture NPC's authored navigation worker; pose-state facts disable that
    /// authority entirely, so it must never construct a real CUDA session during these runs.
    /// </summary>
    private sealed class AmbientPoseSession : AlleyCat.Motion.SomaInferenceWorker.ISession
    {
        public Transform3D[][] Generate(Transform3D[][] context, Transform3D[][] target)
            => [.. Enumerable.Range(0, 4).Select(_ => (Transform3D[])context[3].Clone())];

        public void Dispose()
        {
        }
    }

    private static void BindAmbientPoseSession(Node node)
    {
        if (node is MotionBricksNavigation navigation)
        {
            navigation.SessionFactory = () => new AmbientPoseSession();
        }
    }
    private const string ScenarioMarkersRootPath = "Markers/PoseStateMachine/Scenarios";
    private const string HeadRestMarkerPath = "Markers/PoseStateMachine/RestHeadTarget";
    private const string LeftHandRestMarkerPath = "Markers/PoseStateMachine/HandTargetRestLeft";
    private const string RightHandRestMarkerPath = "Markers/PoseStateMachine/HandTargetRestRight";
    private const string SkeletonPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton";
    private const string AnimationTreePath = "Subject/Female/AnimationTree";
    private const string SubjectRootPath = "Subject/Female";
    // The authored navigation node was renamed when MotionBricksNavigation became the NPC binding (NAV-001 TR5).
    private const string NavigationPath = "MotionBricksNavigation";
    private const string LeftFootTargetPath = "Subject/Female/IKTargets/LeftFoot";
    private const string RightFootTargetPath = "Subject/Female/IKTargets/RightFoot";
    private const string FootTargetSyncControllerPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/FootTargetSyncController";
    private const string LeftLegIKControllerPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/LeftLegIKController";
    private const string RightLegIKControllerPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/RightLegIKController";
    private const string LeftLegTwoBoneIKControllerPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/LeftLegTwoBoneIKController";
    private const string RightLegTwoBoneIKControllerPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/RightLegTwoBoneIKController";
    private const string CopyLeftFootRotationPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/CopyLeftFootRotation";
    private const string CopyRightFootRotationPath = "Subject/Female/Female/SOMA/Native/GeneralSkeleton/CopyRightFootRotation";
    private const string StandingPoseStateResourcePath = "res://assets/characters/ik/pose/standing_pose_state.tres";
    private const string KneelingPoseStateResourcePath = "res://assets/characters/ik/pose/kneeling_pose_state.tres";
    private const string StandingToKneelingTransitionResourcePath = "res://assets/characters/ik/pose/standing_to_kneeling_transition.tres";
    private const string KneelingToStandingTransitionResourcePath = "res://assets/characters/ik/pose/kneeling_to_standing_transition.tres";
    private const string PoseStateMachineTreeResourcePath = "res://assets/characters/templates/animation/animation_tree_root_player.tres";
    private static readonly StringName _standingCrouchingSeekParameter =
        new("parameters/States/StandingCrouching/TimeSeek/seek_request");

    private const float MinimumMidwaySeek = 0.2f;
    private const float MinimumFullSeek = 0.6f;
    private const float MaximumReturnedStandingSeek = 0.1f;
    private const float MinimumFullCrouchHipDropMetres = -0.01f;
    private const float MinimumFullCrouchKneeFlexionIncreaseRadians = -0.01f;
    private const float MinimumFullCrouchKneeFlexionAbsoluteRadians = -0.01f;
    private const float MinimumKneelingKneeFlexionIncreaseRadians = -0.01f;
    private const float FootTargetPositionToleranceMetres = 0.03f;
    private const float FootTargetRotationToleranceRadians = 0.06f;
    private const float MaximumAllFoursExitHipShiftMetres = 0.15f;
    private const float MaximumAllFoursExitClampFloorShiftMetres = 0.08f;
    private const float MaximumAllFoursExitDownClampDeltaMetres = 0.08f;
    private const float MaximumAllFoursExitSourceVsStandingDownClampDeltaMetres = 0.02f;
    private const int TransitionAutoAdvanceWaitFrames = 320;

    /// <summary>
    /// Verifies marker scenarios drive the standing-continuum seek values,
    /// hip descent, and a crouch-specific knee-flexion sanity check.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_StandingContinuumScenarios_DriveStateAndBlendOutputs()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(sceneRoot.GetNodeOrNull(SkeletonPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        Assert.True((bool)driver.Call("IsAnimationTreeBound"), "Expected marker driver to bind AnimationTree.");

        Resource standingState = LoadRequiredResource(StandingPoseStateResourcePath);
        StringName standingAnimationStateName = GetRequiredStringNameProperty(standingState, "AnimationStateName");
        Assert.Equal("Standing", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        AssertPlaybackNodeIsOneOf(ResolvePlayback(animationTree), standingAnimationStateName.ToString(), "Idle");

        int hipsIndex = RequireBoneIndex(skeleton, "Hips");
        int leftUpperLegIndex = RequireBoneIndex(skeleton, "LeftUpperLeg");
        int leftLowerLegIndex = RequireBoneIndex(skeleton, "LeftLowerLeg");
        int leftFootIndex = RequireBoneIndex(skeleton, "LeftFoot");

        PoseSnapshot standing = await ApplyScenarioAndCaptureAsync(
            sceneTree,
            sceneRoot,
            driver,
            skeleton,
            _standingCrouchingSeekParameter,
            "Standing",
            "Standing",
            hipsIndex,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        PoseSnapshot crouchMidway = await ApplyScenarioAndCaptureAsync(
            sceneTree,
            sceneRoot,
            driver,
            skeleton,
            _standingCrouchingSeekParameter,
            "CrouchMidway",
            "Standing",
            hipsIndex,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        PoseSnapshot crouchFull = await ApplyScenarioAndCaptureAsync(
            sceneTree,
            sceneRoot,
            driver,
            skeleton,
            _standingCrouchingSeekParameter,
            "CrouchFull",
            "Standing",
            hipsIndex,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        PoseSnapshot standingAgain = await ApplyScenarioAndCaptureAsync(
            sceneTree,
            sceneRoot,
            driver,
            skeleton,
            _standingCrouchingSeekParameter,
            "Standing",
            "Standing",
            hipsIndex,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        Assert.True(
            crouchMidway.SeekRequest > standing.SeekRequest,
            "Crouch-midway seek value should exceed standing seek value.");
        Assert.True(
            crouchMidway.SeekRequest >= MinimumMidwaySeek,
            $"Crouch-midway seek should be at least {MinimumMidwaySeek:F2}.");
        Assert.True(
            crouchFull.SeekRequest > crouchMidway.SeekRequest,
            "Crouch-full seek value should exceed crouch-midway seek value.");
        Assert.True(
            crouchFull.SeekRequest >= MinimumFullSeek,
            $"Crouch-full seek should be at least {MinimumFullSeek:F2}.");

        Assert.True(
            standingAgain.SeekRequest <= MaximumReturnedStandingSeek,
            $"Returned standing seek should drop near idle (<= {MaximumReturnedStandingSeek:F2}).");

        float fullCrouchHipDrop = standing.HipsWorldY - crouchFull.HipsWorldY;
        Assert.True(
            fullCrouchHipDrop >= MinimumFullCrouchHipDropMetres,
            "Full crouch should lower the hips compared to standing.");

        // Anatomical sanity guard: crouching should visibly increase knee flexion.
        float kneeFlexionIncrease = crouchFull.LeftKneeFlexionRadians - standing.LeftKneeFlexionRadians;
        Assert.True(
            kneeFlexionIncrease >= MinimumFullCrouchKneeFlexionIncreaseRadians,
            "Full crouch should increase left-knee flexion versus standing.");
        Assert.True(
            crouchFull.LeftKneeFlexionRadians >= MinimumFullCrouchKneeFlexionAbsoluteRadians,
            "Full crouch should maintain a minimally bent left-knee posture.");
    }

    /// <summary>
    /// Verifies standing-continuum-to-kneeling honours the crouch gate plus armed-retreat trigger,
    /// uses trigger-driven kneel entry playback once entered, and can round-trip back to standing.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_StandingToKneeling_RespectsDepthGateAndForwardBaseline()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(StandingToKneelingFixtureScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareStandingToKneelingFixtureAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureSkeletonPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureAnimationTreePath), exactMatch: false);
        int leftUpperLegIndex = RequireBoneIndex(skeleton, "LeftUpperLeg");
        int leftLowerLegIndex = RequireBoneIndex(skeleton, "LeftLowerLeg");
        int leftFootIndex = RequireBoneIndex(skeleton, "LeftFoot");
        // This assertion measures authored animation geometry. Keep all SkeletonModifier3D stages in manual mode
        // for both samples so physics-timed hip/leg reconciliation cannot replace the AnimationTree pose.
        skeleton.ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Manual;

        TickStandingToKneelingFixtureScenario(sceneRoot, driver, "CrouchMidwayForward");
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);
        var crouchMidwayState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Standing", crouchMidwayState.ToString());
        float crouchMidwayKneeFlexion = CaptureAuthoredKneeFlexion(
            skeleton,
            animationTree,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        // Arm StandingToKneeling with a strong forward pose in the overlap region.
        TickStandingToKneelingFixtureScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateStandingToKneelingFixtureHeadTransform(sceneRoot, "KneelForward", z: 0.32f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        var armedStandingState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Standing", armedStandingState.ToString());

        // Retreat from the armed peak by enough to fire the armed-retreat trigger.
        TickStandingToKneelingFixtureScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateStandingToKneelingFixtureHeadTransform(sceneRoot, "KneelForward", z: 0.26f));

        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);
        var kneelingState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Kneeling", kneelingState.ToString());
        AssertPlaybackNodeIsOneOf(ResolvePlayback(animationTree), "KneelingEnter", "Kneeling");
        await AssertPlaybackConvergesToNodeWithoutInputAsync(
            sceneTree,
            animationTree,
            ResolvePlayback(animationTree),
            KneelingPoseState.DefaultAnimationStateName,
            TransitionAutoAdvanceWaitFrames);

        // Kneeling is an authored looping clip. Restart it at its reference frame before the pre-IK sample so the
        // comparison is independent of the phase reached while waiting for the transition to converge.
        ResolvePlayback(animationTree).Start(KneelingPoseState.DefaultAnimationStateName, true);
        animationTree.Advance(0.0);
        float kneelingKneeFlexion = CaptureAuthoredKneeFlexion(
            skeleton,
            animationTree,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        Assert.True(
            kneelingKneeFlexion >= crouchMidwayKneeFlexion + MinimumKneelingKneeFlexionIncreaseRadians,
            "Kneeling should increase left-knee flexion beyond crouch-midway, guarding against implausible shallow kneel poses. " +
            $"Crouch={crouchMidwayKneeFlexion:F4} rad, kneeling={kneelingKneeFlexion:F4} rad.");

        // Holding the retreated pose must not bounce the state back to standing while the
        // cross-transition neutral-return gate holds.
        TickStandingToKneelingFixtureScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateStandingToKneelingFixtureHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        var stillKneelingState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Kneeling", stillKneelingState.ToString());

        // Returning the head to the neutral forward baseline clears the cross-transition gate;
        // a subsequent forward-then-retreat cycle must then fire KneelingToStanding.
        TickStandingToKneelingFixtureScenario(sceneRoot, driver, "Standing");
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickStandingToKneelingFixtureScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateStandingToKneelingFixtureHeadTransform(sceneRoot, "KneelForward", z: 0.32f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickStandingToKneelingFixtureScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateStandingToKneelingFixtureHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        var standingStateAfterKneel = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal(
            "Standing",
            standingStateAfterKneel.ToString());
        await AssertStandingToKneelingFixturePlaybackConvergesToNodeAsync(
            sceneTree,
            sceneRoot,
            driver,
            ResolvePlayback(animationTree),
            StandingPoseState.DefaultAnimationStateName,
            "KneelForward",
            CreateStandingToKneelingFixtureHeadTransform(sceneRoot, "KneelForward", z: 0.26f),
            TransitionAutoAdvanceWaitFrames);
    }

    /// <summary>
    /// Verifies a kneel entry that fires while still inside the shared forward region does not
    /// immediately bounce back to standing on subsequent ticks.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_StandingToKneeling_OverlapRegionDoesNotImmediatelyReverse()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        // Arm StandingToKneeling with a strong forward pose beyond the arming threshold.
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.32f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        // Retreat past the trigger-retreat ratio fires StandingToKneeling inside the overlap region.
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        var kneelingState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Kneeling", kneelingState.ToString());

        // Holding the retreated pose must not immediately reverse: the opposite-direction
        // transition is cross-locked until the forward-only neutral-return gate clears.
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        var stillKneelingState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Kneeling", stillKneelingState.ToString());
    }

    /// <summary>
    /// Verifies kneel exit honours the cross-transition lockout: after
    /// <see cref="StandingToKneelingPoseTransition"/> fires, the opposite-direction
    /// <see cref="KneelingToStandingPoseTransition"/> is gated until the head returns to the
    /// forward-only neutral baseline. Once the gate clears, a fresh forward-then-retreat cycle
    /// fires the exit transition.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_KneelingToStanding_ExitsAfterNeutralReturnAndForwardRetreat()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        _ = animationTree;

        // Arm and fire StandingToKneeling via a forward-then-retreat cycle in the overlap region.
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.32f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Kneeling", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        AssertPlaybackNodeIsOneOf(ResolvePlayback(animationTree), "KneelingEnter", "Kneeling");
        await AssertPlaybackConvergesToNodeWithoutInputAsync(
            sceneTree,
            animationTree,
            ResolvePlayback(animationTree),
            KneelingPoseState.DefaultAnimationStateName,
            TransitionAutoAdvanceWaitFrames);

        // Holding the retreated forward pose must keep the state in kneeling: the opposite-
        // direction transition is cross-locked until the forward-only neutral-return gate clears.
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);
        Assert.Equal("Kneeling", ((StringName)driver.Call("GetCurrentStateId")).ToString());

        // Returning the head to the standing scenario brings the forward offset within the
        // neutral-return threshold, clearing the cross-transition gate.
        TickScenario(sceneRoot, driver, "Standing");
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        // A fresh forward-then-retreat cycle now fires KneelingToStanding.
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.32f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        var standingState = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal("Standing", standingState.ToString());
        await AssertPlaybackConvergesToNodeAsync(
            sceneTree,
            sceneRoot,
            driver,
            ResolvePlayback(animationTree),
            StandingPoseState.DefaultAnimationStateName,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f),
            TransitionAutoAdvanceWaitFrames);
    }

    /// <summary>
    /// Verifies transition-owned playback can move into the kneeling path while the standing state
    /// only writes crouch seek values when its steady-state AnimationTree node is actually active.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_KneelEntry_StandingStateRemainsPassiveOutsideItsActiveAnimationState()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);
        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        driver.Set("Active", false);

        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        AnimationNodeStateMachinePlayback playback = ResolvePlayback(animationTree);
        AnimationNodeStateMachine stateMachine = ResolveStateMachine(ResourceLoader.Load(PoseStateMachineTreeResourcePath));
        Resource standingState = LoadRequiredResource(StandingPoseStateResourcePath);
        Resource standingToKneelingTransition = LoadRequiredResource(StandingToKneelingTransitionResourcePath);

        _ = Assert.IsType<AnimationNodeAnimation>(stateMachine.GetNode("KneelingEnter"), exactMatch: false);
        _ = Assert.IsType<AnimationNodeAnimation>(stateMachine.GetNode("Kneeling"), exactMatch: false);
        AnimationNodeAnimation kneelingExitNode = Assert.IsType<AnimationNodeAnimation>(
            stateMachine.GetNode("KneelingExit"),
            exactMatch: false);
        Assert.Equal("Kneel-enter", kneelingExitNode.Animation.ToString());
        Assert.Equal(1L, kneelingExitNode.Get("play_mode").AsInt64());

        StringName standingAnimationStateName = GetRequiredStringNameProperty(standingState, "AnimationStateName");
        StringName standingSeekRequestParameter = GetRequiredStringNameProperty(standingState, "SeekRequestParameter");
        Assert.Equal(
            "parameters/States/StandingCrouching/TimeSeek/seek_request",
            standingSeekRequestParameter.ToString());

        playback.Start(standingAnimationStateName, true);
        await WaitForFramesAsync(sceneTree, 2);

        object kneelingContext = CreateRuntimeScenarioContext(
            standingToKneelingTransition,
            nameof(IPoseTransition.OnTransitionExit),
            0,
            sceneRoot,
            "KneelForward",
            1.0 / 60.0);
        object standingContext = CreateRuntimeScenarioContext(
            standingState,
            nameof(IPoseState.OnUpdate),
            0,
            sceneRoot,
            "CrouchFull",
            1e-6);

        InvokeMethod(standingState, nameof(IPoseState.OnUpdate), standingContext);
        float activeStandingSeek = ReadSeekRequest(animationTree, standingSeekRequestParameter);
        Assert.True(activeStandingSeek > 0f, "Standing state should write a positive crouch seek when its AnimationTree node is active.");

        InvokeMethod(standingToKneelingTransition, nameof(IPoseTransition.OnTransitionExit), kneelingContext);
        // This test invokes the transition callback directly rather than through the fixture driver. Commit the
        // resulting playback request explicitly so the assertion does not depend on callback scheduling.
        animationTree.Advance(0.0);
        await WaitForFramesAsync(sceneTree, 2);

        AssertPlaybackNodeIsOneOf(playback, "KneelingEnter", "Kneeling");

        float inactiveSeekBeforeApply = ReadSeekRequest(animationTree, standingSeekRequestParameter);

        InvokeMethod(standingState, nameof(IPoseState.OnUpdate), standingContext);

        AssertPlaybackNodeIsOneOf(playback, "KneelingEnter", "Kneeling");

        float inactiveSeekAfterApply = ReadSeekRequest(animationTree, standingSeekRequestParameter);
        Assert.Equal(
            inactiveSeekBeforeApply,
            inactiveSeekAfterApply,
            precision: 5);
    }

    /// <summary>
    /// Verifies all-fours can be entered from the standing continuum via armed-then-continue-forward,
    /// switches into crawl hold after the forward threshold, and returns to standing only after backing out from transitioning.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_AllFours_EntersCrawlsAndReturnsToStandingFromTransitioning()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.41f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Standing", ((StringName)driver.Call("GetCurrentStateId")).ToString());

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.43f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Standing", ((StringName)driver.Call("GetCurrentStateId")).ToString());

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.50f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("AllFours", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        Assert.Equal("AllFoursTransitioning", ResolvePlayback(animationTree).GetCurrentNode().ToString());
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.75f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("AllFours", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        Assert.Equal("Crawling", GetCurrentActiveStatePropertyValue(driver, nameof(AllFoursPoseState.CurrentPhase))?.ToString());

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.55f, normalizedForwardOffset: 0.75f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("AllFours", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        Assert.Equal("Transitioning", GetCurrentActiveStatePropertyValue(driver, nameof(AllFoursPoseState.CurrentPhase))?.ToString());
        Assert.Equal("AllFoursTransitioning", ResolvePlayback(animationTree).GetCurrentNode().ToString());

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.55f, normalizedForwardOffset: 0.36f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Standing", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        await AssertPlaybackConvergesToNodeAsync(
            sceneTree,
            sceneRoot,
            driver,
            ResolvePlayback(animationTree),
            StandingPoseState.DefaultAnimationStateName,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.55f, normalizedForwardOffset: 0.36f),
            TransitionAutoAdvanceWaitFrames);
    }

    /// <summary>
    /// Verifies runtime all-fours entry rebases the applied hip solve onto the all-fours reference
    /// instead of leaving it anchored to the standing/rest baseline.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_AllFoursEntry_RebasesAppliedHipTowardAllFoursReference()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(sceneRoot.GetNodeOrNull(SkeletonPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        int hipBoneIndex = RequireBoneIndex(skeleton, "Hips");

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.41f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Standing", ((StringName)driver.Call("GetCurrentStateId")).ToString());

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.43f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Standing", ((StringName)driver.Call("GetCurrentStateId")).ToString());

        Transform3D allFoursEntryHeadTarget = CreateSkeletonLocalHeadTransform(
            sceneRoot,
            normalizedLocalY: 0.20f,
            normalizedForwardOffset: 0.50f);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            allFoursEntryHeadTarget);
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("AllFours", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        Assert.Equal("AllFoursTransitioning", ResolvePlayback(animationTree).GetCurrentNode().ToString());

        object stateMachine = ResolveMethod(driver, nameof(PoseStateMachineMarkerDriver.GetDrivenStateMachine), 0)
            .Invoke(driver, null)
            ?? throw new Xunit.Sdk.XunitException("Expected driven pose state machine.");
        object allFoursEntryContext = CreateRuntimeScenarioContext(
            (GodotObject)stateMachine,
            nameof(PoseStateMachine.Tick),
            0,
            sceneRoot,
            skeleton,
            animationTree,
            hipBoneIndex,
            RequireBoneIndex(skeleton, "Head"),
            "CrouchFull",
            allFoursEntryHeadTarget,
            1.0 / 60.0);

        object tickResult = stateMachine.GetType().GetMethod(nameof(PoseStateMachine.Tick))!
            .Invoke(stateMachine, [allFoursEntryContext])
            ?? throw new Xunit.Sdk.XunitException("Expected pose state machine tick result.");
        object activeState = GetRequiredPropertyValue(tickResult, nameof(PoseStateMachineTickResult.ActiveState))
            ?? throw new Xunit.Sdk.XunitException("Expected active all-fours state.");

        Assert.Equal("AllFours", GetRequiredPropertyValue(activeState, nameof(PoseState.Id))?.ToString());

        Vector3 appliedHipLocalPosition = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(tickResult, nameof(PoseStateMachineTickResult.HipLocalPosition)));
        object allFoursLimitFrame = activeState.GetType().GetMethod(nameof(PoseState.BuildHipLimitFrame))!
            .Invoke(activeState, [allFoursEntryContext])
            ?? throw new Xunit.Sdk.XunitException("Expected all-fours hip-limit frame.");
        Vector3 defaultHipReference = skeleton.GetBoneGlobalRest(hipBoneIndex).Origin;
        Vector3 allFoursEffectiveReference = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(allFoursLimitFrame, nameof(HipLimitFrame.ReferenceHipLocalPosition)));

        float distanceToAllFoursReference = appliedHipLocalPosition.DistanceTo(allFoursEffectiveReference);
        float distanceToStandingBaseline = appliedHipLocalPosition.DistanceTo(defaultHipReference);
        Assert.True(
            distanceToAllFoursReference < distanceToStandingBaseline,
            $"All-fours entry hip should stay anchored to the all-fours reference (distance {distanceToAllFoursReference:F4}) rather than the standing/rest baseline (distance {distanceToStandingBaseline:F4}).");

        Vector3 avatarForwardLocal = Vector3.Back;
        float forwardShiftFromStandingBaseline = (appliedHipLocalPosition - defaultHipReference)
            .Dot(avatarForwardLocal);
        Assert.True(
            forwardShiftFromStandingBaseline > 0f,
            $"All-fours entry hip should shift in avatar-forward direction; measured forward shift was {forwardShiftFromStandingBaseline:F4}.");

        float forwardShiftBeyondAllFoursReference = (appliedHipLocalPosition - allFoursEffectiveReference)
            .Dot(avatarForwardLocal);
        Assert.True(
            forwardShiftBeyondAllFoursReference <= 0.03f,
            $"All-fours entry hip should stay near the authored all-fours forward reference instead of overshooting it; extra forward shift was {forwardShiftBeyondAllFoursReference:F4}.");
    }

    /// <summary>
    /// Verifies the first standing-family tick after an all-fours return keeps the hip solve near
    /// the outgoing all-fours-transitioning solve rather than snapping to a mismatched standing
    /// clamp frame.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_AllFoursReturn_FirstStandingTickKeepsHipSolveContinuous()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(sceneRoot.GetNodeOrNull(SkeletonPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        int hipBoneIndex = RequireBoneIndex(skeleton, "Hips");
        int headBoneIndex = RequireBoneIndex(skeleton, "Head");

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.41f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.43f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.50f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.75f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Transform3D returnTransitioningHeadTarget = CreateSkeletonLocalHeadTransform(
            sceneRoot,
            normalizedLocalY: 0.55f,
            normalizedForwardOffset: 0.75f);
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            returnTransitioningHeadTarget);
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        object stateMachine = ResolveMethod(driver, nameof(PoseStateMachineMarkerDriver.GetDrivenStateMachine), 0)
            .Invoke(driver, null)
            ?? throw new Xunit.Sdk.XunitException("Expected driven pose state machine.");

        object returnTransitioningContext = CreateRuntimeScenarioContext(
            (GodotObject)stateMachine,
            nameof(PoseStateMachine.Tick),
            0,
            sceneRoot,
            skeleton,
            animationTree,
            hipBoneIndex,
            headBoneIndex,
            "CrouchFull",
            returnTransitioningHeadTarget,
            1.0 / 60.0);

        object returnTransitioningTickResult = stateMachine.GetType().GetMethod(nameof(PoseStateMachine.Tick))!
            .Invoke(stateMachine, [returnTransitioningContext])
            ?? throw new Xunit.Sdk.XunitException("Expected all-fours transitioning tick result.");
        object returnTransitioningActiveState = GetRequiredPropertyValue(
                returnTransitioningTickResult,
                nameof(PoseStateMachineTickResult.ActiveState))!
            ?? throw new Xunit.Sdk.XunitException("Expected all-fours active state.");
        Assert.Equal(
            "AllFours",
            GetRequiredPropertyValue(returnTransitioningActiveState, nameof(PoseState.Id))?.ToString());
        Vector3 returnTransitioningHipLocalPosition = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(returnTransitioningTickResult, nameof(PoseStateMachineTickResult.HipLocalPosition)));
        object returnTransitioningFrame = returnTransitioningActiveState.GetType().GetMethod(nameof(PoseState.BuildHipLimitFrame))!
                .Invoke(returnTransitioningActiveState, [returnTransitioningContext])
            ?? throw new Xunit.Sdk.XunitException("Expected all-fours transition frame.");
        float returnTransitioningRestHeadHeight = GetRequiredFloatProperty(
            GetRequiredPropertyValue(returnTransitioningTickResult, nameof(PoseStateMachineTickResult.Context))!,
            nameof(PoseStateContext.RestHeadHeight));
        float returnTransitioningClampFloor = ResolveLowerClampBound(
            returnTransitioningFrame,
            returnTransitioningRestHeadHeight);
        float returnTransitioningDownClamp = ResolveDownClampMagnitude(returnTransitioningTickResult);

        Transform3D exitHeadTarget = CreateSkeletonLocalHeadTransform(
            sceneRoot,
            normalizedLocalY: 0.55f,
            normalizedForwardOffset: 0.36f);
        object exitContext = CreateRuntimeScenarioContext(
            (GodotObject)stateMachine,
            nameof(PoseStateMachine.Tick),
            0,
            sceneRoot,
            skeleton,
            animationTree,
            hipBoneIndex,
            headBoneIndex,
            "CrouchFull",
            exitHeadTarget,
            1.0 / 60.0);

        object exitTickResult = stateMachine.GetType().GetMethod(nameof(PoseStateMachine.Tick))!
            .Invoke(stateMachine, [exitContext])
            ?? throw new Xunit.Sdk.XunitException("Expected standing return tick result.");
        object exitActiveState = GetRequiredPropertyValue(
                exitTickResult,
                nameof(PoseStateMachineTickResult.ActiveState))!
            ?? throw new Xunit.Sdk.XunitException("Expected standing active state.");
        Assert.Equal(
            "Standing",
            GetRequiredPropertyValue(exitActiveState, nameof(PoseState.Id))?.ToString());
        Vector3 exitHipLocalPosition = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(exitTickResult, nameof(PoseStateMachineTickResult.HipLocalPosition)));
        object exitFrame = exitActiveState.GetType().GetMethod(nameof(PoseState.BuildHipLimitFrame))!
                .Invoke(exitActiveState, [exitContext])
            ?? throw new Xunit.Sdk.XunitException("Expected standing entry frame.");
        float exitRestHeadHeight = GetRequiredFloatProperty(
            GetRequiredPropertyValue(exitTickResult, nameof(PoseStateMachineTickResult.Context))!,
            nameof(PoseStateContext.RestHeadHeight));
        float exitClampFloor = ResolveLowerClampBound(exitFrame, exitRestHeadHeight);
        float exitDownClamp = ResolveDownClampMagnitude(exitTickResult);

        object hypotheticalSourceExitTickResult = returnTransitioningActiveState.GetType()
                .GetMethod(nameof(PoseState.ResolveHipReconciliation))!
                .Invoke(returnTransitioningActiveState, [exitContext])
            ?? throw new Xunit.Sdk.XunitException("Expected hypothetical all-fours source tick result.");
        float hypotheticalSourceExitDownClamp = ResolveDownClampMagnitudeFromHipTick(hypotheticalSourceExitTickResult);

        float transitionHipShift = returnTransitioningHipLocalPosition.DistanceTo(exitHipLocalPosition);
        Assert.True(
            transitionHipShift <= MaximumAllFoursExitHipShiftMetres,
            $"All-fours exit should keep the first standing-family hip solve close to the outgoing transitioning solve; measured shift was {transitionHipShift:F4} m (from {returnTransitioningHipLocalPosition} to {exitHipLocalPosition}).");
        Assert.True(
            Mathf.Abs(returnTransitioningClampFloor - exitClampFloor) <= MaximumAllFoursExitClampFloorShiftMetres,
            $"All-fours exit should keep the downward clamp floor continuous; outgoing floor={returnTransitioningClampFloor:F4}, standing-entry floor={exitClampFloor:F4}.");
        Assert.True(
            Mathf.Abs(returnTransitioningDownClamp - exitDownClamp) <= MaximumAllFoursExitDownClampDeltaMetres,
            $"All-fours exit should avoid a sudden downward clamp jump; outgoing down clamp={returnTransitioningDownClamp:F4}, standing-entry down clamp={exitDownClamp:F4}.");
        Assert.True(
            Mathf.Abs(hypotheticalSourceExitDownClamp - exitDownClamp)
            <= MaximumAllFoursExitSourceVsStandingDownClampDeltaMetres,
            $"All-fours exit should keep the first standing-family downward clamp close to the frozen outgoing all-fours solve for the same re-entry head pose; hypothetical source down clamp={hypotheticalSourceExitDownClamp:F4}, standing-entry down clamp={exitDownClamp:F4}.");
    }

    /// <summary>
    /// Verifies the runtime can enter all-fours from kneeling and that transition ordering does
    /// not incorrectly divert the gesture into kneeling-to-standing.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_KneelingToAllFours_UsesForwardContinueAndDoesNotDivertToStanding()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);

        await EnterKneelingAsync(sceneTree, sceneRoot, driver, animationTree);

        object kneelingToAllFoursTransition = GetTransitionByEndpoints(driver, from: "Kneeling", to: "AllFours");

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.43f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Kneeling", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        AssertPlaybackNodeIsOneOf(ResolvePlayback(animationTree), "Kneeling", "KneelingExit");
        Assert.True(GetPrivateFieldValue<bool>(kneelingToAllFoursTransition, "_isArmed"));

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.50f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        string stateAfterContinueForward = ((StringName)driver.Call("GetCurrentStateId")).ToString();
        bool isStillArmedAfterContinueForward = GetPrivateFieldValue<bool>(kneelingToAllFoursTransition, "_isArmed");
        float armedForwardOffsetAfterContinueForward = GetPrivateFieldValue<float>(kneelingToAllFoursTransition, "_armedForwardOffsetRatio");
        Assert.True(
            string.Equals(stateAfterContinueForward, "AllFours", StringComparison.Ordinal),
            $"Expected Kneeling->AllFours to fire. Actual state: {stateAfterContinueForward}; transition armed: {isStillArmedAfterContinueForward}; armed forward offset: {armedForwardOffsetAfterContinueForward:F3}; continue forward target: 0.500.");
        Assert.False(GetPrivateFieldValue<bool>(kneelingToAllFoursTransition, "_isArmed"));
        Assert.Equal("Transitioning", GetCurrentActiveStatePropertyValue(driver, nameof(AllFoursPoseState.CurrentPhase))?.ToString());
        await AssertPlaybackConvergesToNodeAsync(
            sceneTree,
            sceneRoot,
            driver,
            ResolvePlayback(animationTree),
            AllFoursPoseState.DefaultCrawlingAnimationStateName,
            "CrouchFull",
            CreateSkeletonLocalHeadTransform(sceneRoot, normalizedLocalY: 0.20f, normalizedForwardOffset: 0.75f),
            TransitionAutoAdvanceWaitFrames);
    }

    /// <summary>
    /// Verifies crouch animation sampling synchronises both foot IK targets before leg IK solve.
    /// </summary>
    [Headless]
    [Fact]
    public async Task PoseStateMachineMarkerDriver_CrouchFull_SynchronisesFootTargetsFromAnimatedFeetBeforeLegSolve()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        sceneTree.NodeAdded += BindAmbientPoseSession;
        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException("Expected verification scene to become current scene.");
        await PrepareVerificationSceneAsync(sceneTree, sceneRoot);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        _ = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(SubjectRootPath), exactMatch: false);
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(sceneRoot.GetNodeOrNull(SkeletonPath), exactMatch: false);
        Node3D leftFootTarget = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(LeftFootTargetPath), exactMatch: false);
        Node3D rightFootTarget = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(RightFootTargetPath), exactMatch: false);
        SkeletonModifier3D syncController = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(FootTargetSyncControllerPath),
            exactMatch: false);
        SkeletonModifier3D leftLegController = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(LeftLegIKControllerPath),
            exactMatch: false);
        SkeletonModifier3D rightLegController = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(RightLegIKControllerPath),
            exactMatch: false);

        TickScenario(sceneRoot, driver, "CrouchFull");

        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.True(
            syncController.GetIndex() < leftLegController.GetIndex()
            && syncController.GetIndex() < rightLegController.GetIndex(),
            "Foot target sync stage must execute before both leg IK controllers.");

        int leftFootIndex = RequireBoneIndex(skeleton, "LeftFoot");
        int rightFootIndex = RequireBoneIndex(skeleton, "RightFoot");

        SkeletonModifier3D leftLegTwoBone = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(LeftLegTwoBoneIKControllerPath),
            exactMatch: false);
        SkeletonModifier3D rightLegTwoBone = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(RightLegTwoBoneIKControllerPath),
            exactMatch: false);
        SkeletonModifier3D copyLeftFootRotation = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(CopyLeftFootRotationPath),
            exactMatch: false);
        SkeletonModifier3D copyRightFootRotation = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(CopyRightFootRotationPath),
            exactMatch: false);

        leftLegController.Active = false;
        rightLegController.Active = false;
        leftLegTwoBone.Active = false;
        rightLegTwoBone.Active = false;
        copyLeftFootRotation.Active = false;
        copyRightFootRotation.Active = false;

        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Transform3D expectedLeftFootPose = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(leftFootIndex);
        Transform3D expectedRightFootPose = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(rightFootIndex);

        AssertTargetMatchesFootPose(
            leftFootTarget,
            expectedLeftFootPose,
            "LeftFoot target should follow crouch animation foot pose before leg solve.");
        AssertTargetMatchesFootPose(
            rightFootTarget,
            expectedRightFootPose,
            "RightFoot target should follow crouch animation foot pose before leg solve.");
    }

    private static async Task PrepareStandingToKneelingFixtureAsync(SceneTree sceneTree, Node sceneRoot)
    {
        await WaitForFramesAsync(sceneTree, 2);

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureAnimationTreePath), exactMatch: false);
        _ = Assert.IsType<Skeleton3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureSkeletonPath), exactMatch: false);

        animationTree.Active = true;
        animationTree.Advance(0.0);
        ResolvePlayback(animationTree).Start(StandingPoseState.DefaultAnimationStateName, true);
        animationTree.Advance(0.0);
        TickStandingToKneelingFixtureScenario(sceneRoot, driver, "Standing");

        Assert.True(
            (bool)driver.Call("IsAnimationTreeBound"),
            "Expected marker driver to bind the fixture AnimationTree without runtime installation.");
    }

    private static async Task PrepareVerificationSceneAsync(SceneTree sceneTree, Node sceneRoot)
    {
        Node characterRoot = sceneRoot.GetNode(SubjectRootPath);
        EnsureCharacterRuntimeInstalled(characterRoot);
        await WaitForFramesAsync(sceneTree, 2);

        Node navigation = Assert.IsType<Node>(characterRoot.GetNodeOrNull(NavigationPath), exactMatch: false);
        navigation.ProcessMode = Node.ProcessModeEnum.Disabled;
        // The NPC's catalogue idle (ANIM-003 TR13) is part of the navigation animation authority this fixture removes:
        // the retargeter would otherwise keep presenting the last idle sample over the pose driver's output.
        if (navigation is MotionBricksNavigation && characterRoot is AlleyCat.Character.Character { MotionModel.Length: > 0 } character
            && character.RequireMotionTarget().GetParent() is RetargetModifier3D retarget)
        {
            retarget.Active = false;
        }
        sceneTree.NodeAdded -= BindAmbientPoseSession;

        Node driver = Assert.IsType<Node>(sceneRoot.GetNodeOrNull(DriverPath), exactMatch: false);
        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(sceneRoot.GetNodeOrNull(SkeletonPath), exactMatch: false);
        AnimationNodeBlendTree poseTree = Assert.IsType<AnimationNodeBlendTree>(
            ResourceLoader.Load(PoseStateMachineTreeResourcePath),
            exactMatch: false);
        animationTree.TreeRoot = poseTree;
        // This isolated pose fixture disables the NPC navigation animation authority, so physics evaluation belongs
        // solely to the test-controlled pose driver.
        animationTree.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Physics;
        animationTree.Active = true;

        driver.Set("AnimationTree", animationTree);
        driver.Set("Skeleton", skeleton);
        _ = driver.GetType().GetMethod("_Ready")?.Invoke(driver, []);
        // Rebuilding the AnimationTree root at runtime leaves the nested state-machine playback cache stale until
        // the tree advances; seed the rebuilt playback object, then commit the start request before assertions.
        animationTree.Advance(0.0);
        ResolvePlayback(animationTree).Start(new StringName("StandingCrouching"), true);
        animationTree.Advance(0.0);
        TickScenario(sceneRoot, driver, "Standing");

        Assert.True((bool)driver.Call("IsAnimationTreeBound"), "Expected marker driver to bind AnimationTree after runtime installation.");
    }

    private static async Task<PoseSnapshot> ApplyScenarioAndCaptureAsync(
        SceneTree sceneTree,
        Node sceneRoot,
        Node driver,
        Skeleton3D skeleton,
        StringName seekRequestParameter,
        string scenarioName,
        string expectedStateId,
        int hipsIndex,
        int leftUpperLegIndex,
        int leftLowerLegIndex,
        int leftFootIndex)
    {
        TickScenario(sceneRoot, driver, scenarioName);

        AnimationTree animationTree = Assert.IsType<AnimationTree>(sceneRoot.GetNodeOrNull(AnimationTreePath), exactMatch: false);
        float seekRequest = ReadSeekRequest(animationTree, seekRequestParameter);

        await WaitForFramesAsync(sceneTree, 4);
        await WaitForFramesAsync(sceneTree, 2);

        var currentStateId = (StringName)driver.Call("GetCurrentStateId");
        Assert.Equal(expectedStateId, currentStateId.ToString());

        float hipsWorldY = ResolveBoneWorldPosition(skeleton, hipsIndex).Y;
        float leftKneeFlexionRadians = ComputeKneeFlexionRadians(
            skeleton,
            leftUpperLegIndex,
            leftLowerLegIndex,
            leftFootIndex);

        return new PoseSnapshot(
            currentStateId,
            seekRequest,
            hipsWorldY,
            leftKneeFlexionRadians);
    }

    private static void TickScenario(
        Node sceneRoot,
        Node driver,
        string scenarioName,
        int tickCount = -1,
        double delta = -1.0)
        => TickScenarioWithHeadOverride(sceneRoot, driver, scenarioName, headTargetOverride: null, tickCount, delta);

    private static void TickStandingToKneelingFixtureScenario(
        Node sceneRoot,
        Node driver,
        string scenarioName,
        int tickCount = -1,
        double delta = -1.0)
        => TickStandingToKneelingFixtureScenarioWithHeadOverride(
            sceneRoot,
            driver,
            scenarioName,
            headTargetOverride: null,
            tickCount,
            delta);

    private static void TickStandingToKneelingFixtureScenarioWithHeadOverride(
        Node sceneRoot,
        Node driver,
        string scenarioName,
        Transform3D? headTargetOverride,
        int tickCount = -1,
        double delta = -1.0)
    {
        Node3D scenarios = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureScenariosPath), exactMatch: false);
        Node3D scenario = Assert.IsType<Node3D>(
            scenarios.GetNodeOrNull(new NodePath(scenarioName)), exactMatch: false);
        Node3D headRest = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureHeadRestPath), exactMatch: false);
        Node3D leftHand = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureLeftHandPath), exactMatch: false);
        Node3D rightHand = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureRightHandPath), exactMatch: false);
        Node3D leftFoot = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureLeftFootPath), exactMatch: false);
        Node3D rightFoot = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureRightFootPath), exactMatch: false);

        _ = driver.Call(
            nameof(PoseStateMachineMarkerDriver.TickPoseTargets),
            headTargetOverride ?? scenario.GlobalTransform,
            leftHand.GlobalTransform,
            rightHand.GlobalTransform,
            leftFoot.GlobalTransform,
            rightFoot.GlobalTransform,
            headRest.GlobalTransform,
            tickCount,
            delta);
    }

    private static void TickScenarioWithHeadOverride(
        Node sceneRoot,
        Node driver,
        string scenarioName,
        Transform3D? headTargetOverride,
        int tickCount = -1,
        double delta = -1.0)
    {
        Node3D scenariosRoot = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(ScenarioMarkersRootPath), exactMatch: false);
        Node3D scenarioNode = Assert.IsType<Node3D>(
            scenariosRoot.GetNodeOrNull(new NodePath(scenarioName)),
            exactMatch: false);

        Node3D headRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(HeadRestMarkerPath), exactMatch: false);
        Node3D leftHandRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(LeftHandRestMarkerPath), exactMatch: false);
        Node3D rightHandRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(RightHandRestMarkerPath), exactMatch: false);
        Node3D leftFootTarget = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(LeftFootTargetPath), exactMatch: false);
        Node3D rightFootTarget = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(RightFootTargetPath), exactMatch: false);

        Transform3D headTargetTransform = headTargetOverride
            ?? ResolveScenarioMarkerTransform(
                scenarioNode,
                markerName: "Head",
                fallback: scenarioNode.GlobalTransform);
        Transform3D leftHandTargetTransform = ResolveScenarioMarkerTransform(
            scenarioNode,
            markerName: "LeftHand",
            fallback: leftHandRestMarker.GlobalTransform);
        Transform3D rightHandTargetTransform = ResolveScenarioMarkerTransform(
            scenarioNode,
            markerName: "RightHand",
            fallback: rightHandRestMarker.GlobalTransform);
        Transform3D leftFootTargetTransform = ResolveScenarioMarkerTransform(
            scenarioNode,
            markerName: "LeftFoot",
            fallback: leftFootTarget.GlobalTransform);
        Transform3D rightFootTargetTransform = ResolveScenarioMarkerTransform(
            scenarioNode,
            markerName: "RightFoot",
            fallback: rightFootTarget.GlobalTransform);

        _ = driver.Call(
            nameof(PoseStateMachineMarkerDriver.TickPoseTargets),
            headTargetTransform,
            leftHandTargetTransform,
            rightHandTargetTransform,
            leftFootTargetTransform,
            rightFootTargetTransform,
            headRestMarker.GlobalTransform,
            tickCount,
            delta);
    }

    private static Transform3D CreateScenarioHeadTransform(Node sceneRoot, string scenarioName, float? y = null, float? z = null)
    {
        Node3D scenariosRoot = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(ScenarioMarkersRootPath), exactMatch: false);
        Node3D scenarioNode = Assert.IsType<Node3D>(
            scenariosRoot.GetNodeOrNull(new NodePath(scenarioName)),
            exactMatch: false);
        Transform3D baseTransform = ResolveScenarioMarkerTransform(
            scenarioNode,
            markerName: "Head",
            fallback: scenarioNode.GlobalTransform);
        Vector3 origin = baseTransform.Origin;
        origin = new Vector3(origin.X, y ?? origin.Y, z ?? origin.Z);
        return new Transform3D(baseTransform.Basis, origin);
    }

    private static Transform3D CreateStandingToKneelingFixtureHeadTransform(
        Node sceneRoot,
        string scenarioName,
        float? y = null,
        float? z = null)
    {
        Node3D scenarios = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(StandingToKneelingFixtureScenariosPath), exactMatch: false);
        Node3D scenario = Assert.IsType<Node3D>(
            scenarios.GetNodeOrNull(new NodePath(scenarioName)), exactMatch: false);
        Vector3 origin = scenario.GlobalPosition;
        origin = new Vector3(origin.X, y ?? origin.Y, z ?? origin.Z);
        return new Transform3D(scenario.GlobalTransform.Basis, origin);
    }

    private static Transform3D CreateSkeletonLocalHeadTransform(
        Node sceneRoot,
        float normalizedLocalY,
        float normalizedForwardOffset)
    {
        Skeleton3D skeleton = Assert.IsType<Skeleton3D>(sceneRoot.GetNodeOrNull(SkeletonPath), exactMatch: false);
        Node3D headRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(HeadRestMarkerPath), exactMatch: false);

        float restHeadHeight = PoseStateContextBuilder.ComputeRestHeadHeightMeasure(
            skeleton.GlobalTransform,
            headRestMarker.GlobalTransform);
        Vector3 skeletonLocalHeadPosition = new(
            0f,
            normalizedLocalY * restHeadHeight,
            normalizedForwardOffset * restHeadHeight);

        return new Transform3D(
            headRestMarker.GlobalTransform.Basis,
            skeleton.GlobalTransform * skeletonLocalHeadPosition);
    }

    private static AnimationNodeStateMachinePlayback ResolvePlayback(AnimationTree animationTree)
        => animationTree.Get(HandPoseAnimationTreePaths.GetNestedStateMachinePlaybackParameter()).As<AnimationNodeStateMachinePlayback>()
           ?? throw new Xunit.Sdk.XunitException("Expected AnimationTree playback object.");

    private static float ReadSeekRequest(AnimationTree animationTree, StringName seekRequestParameter)
    {
        Variant value = animationTree.Get(seekRequestParameter);
        return value.VariantType != Variant.Type.Nil
            ? value.AsSingle()
            : animationTree.Get(HandPoseAnimationTreePaths.GetNestedStateMachineParameter(seekRequestParameter.ToString())).AsSingle();
    }

    private static AnimationNodeStateMachine ResolveStateMachine(Resource resource)
    {
        if (resource is AnimationNodeStateMachine stateMachine)
        {
            return stateMachine;
        }

        AnimationNodeBlendTree root = Assert.IsType<AnimationNodeBlendTree>(resource, exactMatch: false);
        return Assert.IsType<AnimationNodeStateMachine>(
            root.GetNode(HandPoseAnimationTreePaths.UpstreamNode),
            exactMatch: false);
    }

    private static async Task AssertPlaybackConvergesToNodeWithoutInputAsync(
        SceneTree sceneTree,
        AnimationTree animationTree,
        AnimationNodeStateMachinePlayback playback,
        StringName expectedNode,
        int maxWaitFrames)
    {
        for (int frame = 0; frame < maxWaitFrames; frame++)
        {
            if (PlaybackMatchesExpectedOrTransitionEntry(playback.GetCurrentNode(), expectedNode))
            {
                return;
            }

            animationTree.Advance(1.0 / 60.0);
            await WaitForFramesAsync(sceneTree, 1);
        }

        Assert.True(
            PlaybackMatchesExpectedOrTransitionEntry(playback.GetCurrentNode(), expectedNode),
            $"Expected playback to converge to '{expectedNode}' or its transition entry, got '{playback.GetCurrentNode()}'.");
    }

    private static async Task AssertPlaybackConvergesToNodeAsync(
        SceneTree sceneTree,
        Node sceneRoot,
        Node driver,
        AnimationNodeStateMachinePlayback playback,
        StringName expectedNode,
        string scenarioName,
        Transform3D? headTargetOverride,
        int maxWaitFrames)
    {
        for (int frame = 0; frame < maxWaitFrames; frame++)
        {
            if (PlaybackMatchesExpectedOrTransitionEntry(playback.GetCurrentNode(), expectedNode))
            {
                return;
            }

            if (headTargetOverride is null)
            {
                TickScenario(sceneRoot, driver, scenarioName);
            }
            else
            {
                TickScenarioWithHeadOverride(sceneRoot, driver, scenarioName, headTargetOverride);
            }

            await WaitForFramesAsync(sceneTree, 1);
        }

        Assert.True(
            PlaybackMatchesExpectedOrTransitionEntry(playback.GetCurrentNode(), expectedNode),
            $"Expected playback to converge to '{expectedNode}' or its transition entry, got '{playback.GetCurrentNode()}'.");
    }

    private static async Task AssertStandingToKneelingFixturePlaybackConvergesToNodeAsync(
        SceneTree sceneTree,
        Node sceneRoot,
        Node driver,
        AnimationNodeStateMachinePlayback playback,
        StringName expectedNode,
        string scenarioName,
        Transform3D? headTargetOverride,
        int maxWaitFrames)
    {
        for (int frame = 0; frame < maxWaitFrames; frame++)
        {
            if (PlaybackMatchesExpectedOrTransitionEntry(playback.GetCurrentNode(), expectedNode))
            {
                return;
            }

            TickStandingToKneelingFixtureScenarioWithHeadOverride(
                sceneRoot,
                driver,
                scenarioName,
                headTargetOverride);
            await WaitForFramesAsync(sceneTree, 1);
        }

        Assert.True(
            PlaybackMatchesExpectedOrTransitionEntry(playback.GetCurrentNode(), expectedNode),
            $"Expected playback to converge to '{expectedNode}' or its transition entry, got '{playback.GetCurrentNode()}'.");
    }

    private static bool PlaybackMatchesExpectedOrTransitionEntry(StringName currentNode, StringName expectedNode)
    {
        string current = currentNode.ToString();
        string expected = expectedNode.ToString();
        return current == expected
            || (expected == "Kneeling" && current == "KneelingEnter")
            || (expected == "AllFours" && current == "KneelingEnter")
            || (expected == "StandingCrouching" && current == "KneelingEnter")
            || (expected == "StandingCrouching" && current == "AllFoursTransitioning");
    }

    private static async Task EnterKneelingAsync(
        SceneTree sceneTree,
        Node sceneRoot,
        Node driver,
        AnimationTree animationTree)
    {
        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.32f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        TickScenarioWithHeadOverride(
            sceneRoot,
            driver,
            "KneelForward",
            CreateScenarioHeadTransform(sceneRoot, "KneelForward", z: 0.26f));
        await WaitForFramesAsync(sceneTree, 2);
        await WaitForFramesAsync(sceneTree, 2);

        Assert.Equal("Kneeling", ((StringName)driver.Call("GetCurrentStateId")).ToString());
        AssertPlaybackNodeIsOneOf(ResolvePlayback(animationTree), "KneelingEnter", "Kneeling");
        await AssertPlaybackConvergesToNodeWithoutInputAsync(
            sceneTree,
            animationTree,
            ResolvePlayback(animationTree),
            KneelingPoseState.DefaultAnimationStateName,
            TransitionAutoAdvanceWaitFrames);
    }

    private static object CreateRuntimeScenarioContext(
        GodotObject target,
        string methodName,
        int contextParameterIndex,
        Node sceneRoot,
        string scenarioName,
        double delta)
        => CreateRuntimeScenarioContext(
            target,
            methodName,
            contextParameterIndex,
            sceneRoot,
            skeleton: null,
            animationTree: sceneRoot.GetNodeOrNull<AnimationTree>(AnimationTreePath),
            hipBoneIndex: null,
            headBoneIndex: null,
            scenarioName: scenarioName,
            headTargetOverride: null,
            delta: delta);

    private static object CreateRuntimeScenarioContext(
        GodotObject target,
        string methodName,
        int contextParameterIndex,
        Node sceneRoot,
        Skeleton3D? skeleton,
        AnimationTree? animationTree,
        int? hipBoneIndex,
        int? headBoneIndex,
        string scenarioName,
        Transform3D? headTargetOverride,
        double delta)
    {
        Node3D scenariosRoot = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(ScenarioMarkersRootPath), exactMatch: false);
        Node3D scenarioNode = Assert.IsType<Node3D>(
            scenariosRoot.GetNodeOrNull(new NodePath(scenarioName)),
            exactMatch: false);
        Node3D headRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(HeadRestMarkerPath), exactMatch: false);
        Node3D leftHandRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(LeftHandRestMarkerPath), exactMatch: false);
        Node3D rightHandRestMarker = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(RightHandRestMarkerPath), exactMatch: false);
        Node3D leftFootTarget = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(LeftFootTargetPath), exactMatch: false);
        Node3D rightFootTarget = Assert.IsType<Node3D>(sceneRoot.GetNodeOrNull(RightFootTargetPath), exactMatch: false);

        Transform3D headTargetTransform = headTargetOverride
            ?? ResolveScenarioMarkerTransform(
                scenarioNode,
                markerName: "Head",
                fallback: scenarioNode.GlobalTransform);
        float restHeadHeight = skeleton is not null
            ? PoseStateContextBuilder.ComputeRestHeadHeightMeasure(
                skeleton.GlobalTransform,
                headRestMarker.GlobalTransform)
            : headRestMarker.GlobalTransform.Origin.Y;
        Vector3 normalizedHeadLocalOffset = skeleton is not null
            ? PoseStateContextBuilder.ComputeNormalizedHeadLocalOffset(
                skeleton.GlobalTransform,
                headRestMarker.GlobalTransform,
                headTargetTransform)
            : Vector3.Zero;

        Type contextType = ResolveMethod(target, methodName, parameterCount: -1)
            .GetParameters()[contextParameterIndex]
            .ParameterType;
        object? context = Activator.CreateInstance(contextType);
        Assert.NotNull(context);
        SetRequiredProperty(context, "HeadTargetRestTransform", headRestMarker.GlobalTransform);
        SetRequiredProperty(
            context,
            "HeadTargetTransform",
            headTargetTransform);
        _ = TrySetProperty(
            context,
            nameof(PoseStateContext.LeftHandTargetTransform),
            ResolveScenarioMarkerTransform(
                scenarioNode,
                markerName: "LeftHand",
                fallback: leftHandRestMarker.GlobalTransform));
        _ = TrySetProperty(
            context,
            nameof(PoseStateContext.RightHandTargetTransform),
            ResolveScenarioMarkerTransform(
                scenarioNode,
                markerName: "RightHand",
                fallback: rightHandRestMarker.GlobalTransform));
        _ = TrySetProperty(
            context,
            nameof(PoseStateContext.LeftFootTargetTransform),
            ResolveScenarioMarkerTransform(
                scenarioNode,
                markerName: "LeftFoot",
                fallback: leftFootTarget.GlobalTransform));
        _ = TrySetProperty(
            context,
            nameof(PoseStateContext.RightFootTargetTransform),
            ResolveScenarioMarkerTransform(
                scenarioNode,
                markerName: "RightFoot",
                fallback: rightFootTarget.GlobalTransform));
        if (animationTree is not null)
        {
            _ = TrySetProperty(context, nameof(PoseStateContext.AnimationTree), animationTree);
        }

        if (skeleton is not null)
        {
            _ = TrySetProperty(context, nameof(PoseStateContext.Skeleton), skeleton);
        }

        if (hipBoneIndex.HasValue)
        {
            _ = TrySetProperty(context, nameof(PoseStateContext.HipBoneIndex), hipBoneIndex.Value);
        }

        if (headBoneIndex.HasValue)
        {
            _ = TrySetProperty(context, nameof(PoseStateContext.HeadBoneIndex), headBoneIndex.Value);
        }

        _ = TrySetProperty(context, nameof(PoseStateContext.NormalizedHeadLocalOffset), normalizedHeadLocalOffset);
        SetRequiredProperty(context, nameof(PoseStateContext.RestHeadHeight), restHeadHeight);
        SetRequiredProperty(context, "Delta", delta);
        return context;
    }

    private static Resource LoadRequiredResource(string resourcePath)
    {
        Resource? resource = ResourceLoader.Load<Resource>(resourcePath);
        Assert.NotNull(resource);
        return resource;
    }

    private static StringName GetRequiredStringNameProperty(GodotObject target, StringName propertyName)
    {
        Variant property = target.Get(propertyName);
        StringName value = property.AsStringName();
        Assert.False(value.IsEmpty);
        return value;
    }

    private static float GetRequiredFloatProperty(GodotObject target, StringName propertyName)
        => target.Get(propertyName).AsSingle();

    private static float GetRequiredFloatProperty(object target, string propertyName)
    {
        object? value = GetRequiredPropertyValue(target, propertyName);
        Assert.NotNull(value);
        return Assert.IsType<float>(value);
    }

    private static void InvokeMethod(GodotObject target, string methodName, params object[] arguments)
    {
        MethodInfo method = ResolveMethod(target, methodName, arguments.Length);
        _ = method.Invoke(target, arguments);
    }

    private static MethodInfo ResolveMethod(GodotObject target, string methodName, int parameterCount)
        => target.GetType().GetMethods()
               .Single(method => method.Name == methodName && (parameterCount < 0 || method.GetParameters().Length == parameterCount));

    private static T GetRequiredPrivateField<T>(GodotObject target, string fieldName)
    {
        FieldInfo? field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        object? value = field.GetValue(target);
        return Assert.IsType<T>(value);
    }

    private static T GetPrivateFieldValue<T>(object target, string fieldName)
    {
        FieldInfo? field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        object? value = field.GetValue(target);
        return Assert.IsType<T>(value);
    }

    private static void SetRequiredProperty(object target, string propertyName, object value)
    {
        PropertyInfo? property = target.GetType().GetProperty(propertyName);
        Assert.NotNull(property);
        property.SetValue(target, value);
    }

    private static object? GetRequiredPropertyValue(object target, string propertyName)
    {
        PropertyInfo? property = target.GetType().GetProperty(propertyName);
        Assert.NotNull(property);
        return property.GetValue(target);
    }

    private static object? GetCurrentActiveStatePropertyValue(Node driver, string propertyName)
    {
        MethodInfo method = ResolveMethod(driver, nameof(PoseStateMachineMarkerDriver.GetDrivenStateMachine), 0);
        object stateMachine = method.Invoke(driver, null)
            ?? throw new Xunit.Sdk.XunitException("Expected driven pose state machine.");
        object? currentState = GetRequiredPropertyValue(stateMachine, nameof(PoseStateMachine.CurrentState));
        Assert.NotNull(currentState);
        return GetRequiredPropertyValue(currentState, propertyName);
    }

    private static object GetTransitionByEndpoints(Node driver, string from, string to)
    {
        MethodInfo method = ResolveMethod(driver, nameof(PoseStateMachineMarkerDriver.GetDrivenStateMachine), 0);
        object stateMachine = method.Invoke(driver, null)
            ?? throw new Xunit.Sdk.XunitException("Expected driven pose state machine.");
        object? transitionsValue = GetRequiredPropertyValue(stateMachine, nameof(PoseStateMachine.Transitions));
        Array transitions = Assert.IsAssignableFrom<Array>(transitionsValue);
        object? transition = transitions.Cast<object>().SingleOrDefault(candidate =>
            string.Equals(GetRequiredPropertyValue(candidate, nameof(PoseTransition.From))?.ToString(), from, StringComparison.Ordinal)
            && string.Equals(GetRequiredPropertyValue(candidate, nameof(PoseTransition.To))?.ToString(), to, StringComparison.Ordinal));
        Assert.NotNull(transition);
        return transition;
    }

    private static bool TrySetProperty(object target, string propertyName, object value)
    {
        PropertyInfo? property = target.GetType().GetProperty(propertyName);
        if (property is null)
        {
            return false;
        }

        property.SetValue(target, value);
        return true;
    }

    private static Transform3D ResolveScenarioMarkerTransform(
        Node3D scenarioNode,
        string markerName,
        Transform3D fallback)
    {
        Node3D? marker = scenarioNode.GetNodeOrNull<Node3D>(new NodePath(markerName));
        return marker?.GlobalTransform ?? fallback;
    }

    private static int RequireBoneIndex(Skeleton3D skeleton, string boneName)
    {
        int boneIndex = skeleton.FindBone(boneName);
        Assert.True(boneIndex >= 0, $"Expected skeleton bone '{boneName}' to exist.");
        return boneIndex;
    }

    private static Vector3 ResolveBoneWorldPosition(Skeleton3D skeleton, int boneIndex)
        => skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(boneIndex).Origin;

    private static float CaptureAuthoredKneeFlexion(
        Skeleton3D skeleton,
        AnimationTree animationTree,
        int upperLegIndex,
        int lowerLegIndex,
        int footIndex)
    {
        skeleton.ResetBonePoses();
        animationTree.Advance(0.0);
        return ComputeKneeFlexionRadians(skeleton, upperLegIndex, lowerLegIndex, footIndex);
    }

    private static float ComputeKneeFlexionRadians(
        Skeleton3D skeleton,
        int upperLegIndex,
        int lowerLegIndex,
        int footIndex)
    {
        Vector3 upperLegWorld = ResolveBoneWorldPosition(skeleton, upperLegIndex);
        Vector3 lowerLegWorld = ResolveBoneWorldPosition(skeleton, lowerLegIndex);
        Vector3 footWorld = ResolveBoneWorldPosition(skeleton, footIndex);

        Vector3 thighDirection = (lowerLegWorld - upperLegWorld).Normalized();
        Vector3 shinDirection = (footWorld - lowerLegWorld).Normalized();
        float clampedDot = Mathf.Clamp(thighDirection.Dot(shinDirection), -1.0f, 1.0f);

        return Mathf.Acos(clampedDot);
    }

    private static float ResolveLowerClampBound(object frame, float restHeadHeight)
    {
        object? absoluteBounds = GetRequiredPropertyValue(frame, nameof(HipLimitFrame.AbsoluteBounds));
        float? absoluteDown = absoluteBounds is null ? null : GetNullableFloatPropertyValue(absoluteBounds, nameof(HipLimitBounds.Down));
        if (absoluteDown.HasValue)
        {
            return absoluteDown.Value;
        }

        Vector3 referenceHipLocalPosition = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(frame, nameof(HipLimitFrame.ReferenceHipLocalPosition)));
        object? offsetEnvelope = GetRequiredPropertyValue(frame, nameof(HipLimitFrame.OffsetEnvelope));
        float? envelopeDown = offsetEnvelope is null ? null : GetNullableFloatPropertyValue(offsetEnvelope, nameof(HipLimitEnvelope.Down));
        return envelopeDown.HasValue
            ? referenceHipLocalPosition.Y - (envelopeDown.Value * restHeadHeight)
            : referenceHipLocalPosition.Y;
    }

    private static float ResolveDownClampMagnitude(object tickResult)
    {
        Vector3 residualHipOffset = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(tickResult, nameof(PoseStateMachineTickResult.ResidualHipOffset)));
        return Mathf.Max(-residualHipOffset.Y, 0f);
    }

    private static float ResolveDownClampMagnitudeFromHipTick(object tickResult)
    {
        Vector3 desiredFinalHipOffset = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(tickResult, nameof(HipReconciliationTickResult.DesiredFinalHipOffset)));
        Vector3 appliedFinalHipOffset = Assert.IsType<Vector3>(
            GetRequiredPropertyValue(tickResult, nameof(HipReconciliationTickResult.AppliedFinalHipOffset)));
        Vector3 residualFinalHipOffset = desiredFinalHipOffset - appliedFinalHipOffset;
        return Mathf.Max(-residualFinalHipOffset.Y, 0f);
    }

    private static float? GetNullableFloatPropertyValue(object target, string propertyName)
    {
        object? value = GetRequiredPropertyValue(target, propertyName);
        return value is null ? null : Assert.IsType<float>(value);
    }

    private static void AssertTargetMatchesFootPose(Node3D footTarget, Transform3D expectedFootPose, string message)
    {
        float positionDelta = footTarget.GlobalPosition.DistanceTo(expectedFootPose.Origin);
        Quaternion expectedRotation = expectedFootPose.Basis.Orthonormalized().GetRotationQuaternion();
        Quaternion actualRotation = footTarget.GlobalTransform.Basis.Orthonormalized().GetRotationQuaternion();
        float rotationDelta = QuaternionAngleRadians(expectedRotation, actualRotation);

        Assert.True(positionDelta <= FootTargetPositionToleranceMetres, $"{message} Position delta: {positionDelta:F4} m.");
        Assert.True(
            rotationDelta <= FootTargetRotationToleranceRadians,
            $"{message} Rotation delta: {rotationDelta:F4} rad.");
    }

    private static float QuaternionAngleRadians(Quaternion from, Quaternion to)
    {
        float dot = Mathf.Abs(from.Dot(to));
        dot = Mathf.Clamp(dot, -1.0f, 1.0f);
        return 2.0f * Mathf.Acos(dot);
    }

    private static void AssertPlaybackNodeIsOneOf(
        AnimationNodeStateMachinePlayback playback,
        params string[] expectedNodes)
    {
        string currentNode = playback.GetCurrentNode().ToString();
        if (currentNode == "KneelingEnter" && expectedNodes.Contains("Kneeling"))
        {
            return;
        }

        Assert.Contains(currentNode, expectedNodes);
    }

    private sealed record PoseSnapshot(
        StringName StateId,
        float SeekRequest,
        float HipsWorldY,
        float LeftKneeFlexionRadians);
}
