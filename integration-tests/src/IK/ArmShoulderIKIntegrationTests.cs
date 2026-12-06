using System.Text;
using Godot;
using Xunit;
using static AlleyCat.IntegrationTests.Support.TestUtils;

namespace AlleyCat.IntegrationTests.IK;

/// <summary>
/// Integration tests for arm and shoulder IK pole-target placement.
/// Each pose verifies that the pole target points in the expected anatomical
/// direction and that the IK solver brings the hand close to the target.
/// </summary>
public sealed class ArmShoulderIKIntegrationTests
{
    /// <summary>
    /// Native-free endpoint for the authored NPC navigation worker. Arm IK frame facts never verify locomotion;
    /// binding this before Ready keeps the unrelated MotionBricksNavigation from constructing a real CUDA session
    /// (its worker is eager) while every arm assertion keeps running on production nodes.
    /// </summary>
    private sealed class AmbientArmSession : AlleyCat.Motion.SomaInferenceWorker.ISession
    {
        public Transform3D[][] Generate(Transform3D[][] context, Transform3D[][] target)
            => [.. Enumerable.Range(0, 4).Select(_ => (Transform3D[])context[3].Clone())];

        public void Dispose()
        {
        }
    }

    private static void BindAmbientArmSession(Node node)
    {
        if (node is Navigation.MotionBricksNavigation navigation)
        {
            navigation.SessionFactory = () => new AmbientArmSession();
        }
    }

    private const string VerificationScenePath = "res://tests/ik/arm_shoulder_ik_test.tscn";
    private const string PlayerScenePath = "res://assets/characters/reference/ally_player.tscn";
    private const string NPCScenePath = "res://assets/characters/reference/ally_npc.tscn";
    private const string HandTargetPosesPath = "Markers/HandTargetPoses";
    private const string LeftHandTargetPath = "Markers/LeftHandTarget";
    private const string RightHandTargetPath = "Markers/RightHandTarget";
    private const string LeftPoleTargetPath = "Markers/LeftPoleTarget";
    private const string RightPoleTargetPath = "Markers/RightPoleTarget";
    private const string LeftArmControllerPath = "Subject/Female/Female/GeneralSkeleton/LeftArmIKController";
    private const string RightArmControllerPath = "Subject/Female/Female/GeneralSkeleton/RightArmIKController";
    private const string CanonicalPoleAnchorSetPath = "res://assets/characters/templates/ik/arm_ik_target_set.tres";
    private const string ArmIKControllerScriptPath = "res://src/IK/ArmIKController.cs";
    private const string PoleAnchorSetScriptPath = "res://src/IK/Anchors/ArmPoleAnchorSetResource.cs";
    private const string PoleAnchorScriptPath = "res://src/IK/Anchors/ArmPoleAnchorResource.cs";

    private const float MinimumPoleDirectionAlignment = 0.3f;
    private const float MaximumHandResidualDistance = 0.15f;
    private const float PoleOffsetFloorToleranceMetres = 0.005f;
    private const float RuntimePoleSideMinimum = 0.08f;
    private const float RuntimeElbowSideMinimum = 0.015f;

    private static readonly string[] _expectedCanonicalAnchorNames =
    [
        "Lowered",
        "Forward",
        "Overhead",
        "Side",
        "BehindHead",
        "Chest",
        "BehindLateral",
        "ShoulderLowLateralPosterior",
        "ArmBentChestLevel",
    ];

    private enum ExpectedPoleDirection
    {
        LaterallyOutward,
        Posterior,
    }

    private readonly record struct PoseDefinition(
        string LeftMarkerName,
        string RightMarkerName,
        string Slug,
        ExpectedPoleDirection PoleDirection);

    private static readonly PoseDefinition[] _poses =
    [
        new("LeftLowered", "RightLowered", "lowered", ExpectedPoleDirection.LaterallyOutward),
        new("LeftForward", "RightForward", "forward", ExpectedPoleDirection.LaterallyOutward),
        new("LeftOverhead", "RightOverhead", "overhead", ExpectedPoleDirection.LaterallyOutward),
        new("LeftSide", "RightSide", "side", ExpectedPoleDirection.Posterior),
        new("LeftBehindHead", "RightBehindHead", "behind-head", ExpectedPoleDirection.LaterallyOutward),
        new("LeftChest", "RightChest", "chest", ExpectedPoleDirection.LaterallyOutward),
    ];

    /// <summary>
    /// Loads the verification scene, iterates all required arm poses, and
    /// asserts that each pole target aligns with its expected anatomical direction
    /// while the IK solver keeps the hand within tolerance of the target.
    /// </summary>
    [Fact]
    public async Task ArmIk_VerificationScene_PoleTargetsTrackExpectedDirectionsForRequiredPoses()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException(
                "Expected verification scene to become current scene.");

        // Resolve scene nodes.
        Node3D handTargetPoses = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(HandTargetPosesPath), exactMatch: false);
        Node3D leftHandTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(LeftHandTargetPath), exactMatch: false);
        Node3D rightHandTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(RightHandTargetPath), exactMatch: false);
        Node3D leftPoleTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(LeftPoleTargetPath), exactMatch: false);
        Node3D rightPoleTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(RightPoleTargetPath), exactMatch: false);

        Skeleton3D skeleton = FindFirstSkeleton(sceneRoot)
            ?? throw new Xunit.Sdk.XunitException(
                "Expected at least one Skeleton3D in the verification scene.");

        Dictionary<string, Node3D> poseMarkers = ResolvePoseMarkers(handTargetPoses);

        // Resolve bone indices.
        int hipsIdx = RequireBone(skeleton, "Hips");
        int neckIdx = RequireBone(skeleton, "Neck");
        int lShoulderIdx = RequireBone(skeleton, "LeftShoulder");
        int rShoulderIdx = RequireBone(skeleton, "RightShoulder");
        int lUpperArmIdx = RequireBone(skeleton, "LeftUpperArm");
        int rUpperArmIdx = RequireBone(skeleton, "RightUpperArm");
        int lHandIdx = RequireBone(skeleton, "LeftHand");
        int rHandIdx = RequireBone(skeleton, "RightHand");

        var failures = new List<string>();

        for (int poseIndex = 0; poseIndex < _poses.Length; poseIndex++)
        {
            PoseDefinition pose = _poses[poseIndex];

            Node3D leftMarker = poseMarkers[pose.LeftMarkerName];
            Node3D rightMarker = poseMarkers[pose.RightMarkerName];

            // Drive the IK targets to the current pose markers.
            leftHandTarget.GlobalTransform = leftMarker.GlobalTransform;
            rightHandTarget.GlobalTransform = rightMarker.GlobalTransform;

            // Wait for the skeleton modifier pipeline to fully settle.
            // The pipeline runs ArmIKController → TwoBoneIK3D → CopyTransformModifier3D
            // each frame. Wait for multiple skeleton updates to ensure convergence.
            for (int settle = 0; settle < 4; settle++)
            {
                _ = await sceneTree.ToSignal(skeleton, Skeleton3D.SignalName.SkeletonUpdated);
            }

            // Compute body reference frame.
            Basis bodyBasisInverse = ComputeBodyBasisInverse(
                skeleton, hipsIdx, neckIdx, lShoulderIdx, rShoulderIdx);

            // --- Left arm assertions ---
            var poseFailures = new StringBuilder();

            AssertArmPole(
                poseFailures,
                skeleton,
                bodyBasisInverse,
                leftPoleTarget,
                leftHandTarget,
                lUpperArmIdx,
                lHandIdx,
                pose.PoleDirection,
                isLeftArm: true,
                pose.Slug);

            // --- Right arm assertions ---
            AssertArmPole(
                poseFailures,
                skeleton,
                bodyBasisInverse,
                rightPoleTarget,
                rightHandTarget,
                rUpperArmIdx,
                rHandIdx,
                pose.PoleDirection,
                isLeftArm: false,
                pose.Slug);

            if (poseFailures.Length > 0)
            {
                failures.Add(poseFailures.ToString());
            }
        }

        if (failures.Count > 0)
        {
            Assert.Fail(string.Join("\n", failures));
        }
    }

    /// <summary>
    /// Verifies both arm controllers expose a typed, non-null pole-anchor resource.
    /// </summary>
    [Fact]
    public async Task ArmIk_VerificationScene_ArmControllersHaveTypedPoleAnchorSetResource()
    {
        (Node _, SkeletonModifier3D leftArmController, SkeletonModifier3D rightArmController)
            = await LoadVerificationSceneArmControllersAsync();

        AssertTypedPoleAnchorSetConfigured(leftArmController, "left");
        AssertTypedPoleAnchorSetConfigured(rightArmController, "right");
    }

    /// <summary>
    /// Verifies the canonical arm pole-anchor resource contains all required authored anchors.
    /// </summary>
    [Fact]
    public void ArmIk_CanonicalPoleAnchorSetResource_ContainsAllRequiredAnchors()
    {
        Resource? canonicalAnchorSet = GD.Load<Resource>(CanonicalPoleAnchorSetPath);

        Assert.True(
            canonicalAnchorSet is not null,
            $"Expected canonical pole-anchor resource at '{CanonicalPoleAnchorSetPath}'.");

        AssertScriptPath(
            canonicalAnchorSet,
            PoleAnchorSetScriptPath,
            "canonical pole-anchor set resource");

        Godot.Collections.Array anchors = ReadGodotArrayProperty(
            canonicalAnchorSet,
            "Anchors");

        Assert.True(
            anchors.Count >= _expectedCanonicalAnchorNames.Length,
            "Canonical pole-anchor resource must include all required anchors. " +
            $"Expected at least {_expectedCanonicalAnchorNames.Length}, got {anchors.Count}.");

        var names = new HashSet<string>(StringComparer.Ordinal);

        for (int index = 0; index < anchors.Count; index++)
        {
            Variant anchorVariant = anchors[index];

            Assert.Equal(
                Variant.Type.Object,
                anchorVariant.VariantType);

            Resource anchor = Assert.IsType<Resource>(anchorVariant.AsGodotObject(), exactMatch: false);
            AssertScriptPath(
                anchor,
                PoleAnchorScriptPath,
                $"anchor at index {index}");

            string name = anchor.Get("Name").ToString();

            Assert.False(
                string.IsNullOrWhiteSpace(name),
                $"Anchor at index {index} in '{CanonicalPoleAnchorSetPath}' has an empty name.");

            _ = names.Add(name);
        }

        string[] missingNames =
        [
            .._expectedCanonicalAnchorNames.Where(expectedName => !names.Contains(expectedName)),
        ];

        Assert.True(
            missingNames.Length == 0,
            "Canonical pole-anchor resource is missing required anchors: " +
            string.Join(", ", missingNames));
    }

    /// <summary>
    /// Verifies left/right arm controllers share one pole-anchor resource and opposite side configuration.
    /// </summary>
    [Fact]
    public async Task ArmIk_VerificationScene_SharedPoleAnchorSetUsesOppositeArmSidesForSymmetry()
    {
        (Node _, SkeletonModifier3D leftArmController, SkeletonModifier3D rightArmController)
            = await LoadVerificationSceneArmControllersAsync();

        Resource leftAnchorSet = RequirePoleAnchorSetResource(leftArmController, "left");
        Resource rightAnchorSet = RequirePoleAnchorSetResource(rightArmController, "right");

        Assert.Equal(0L, ReadIntProperty(leftArmController, "Side"));
        Assert.Equal(1L, ReadIntProperty(rightArmController, "Side"));

        Assert.Same(
            leftAnchorSet,
            rightAnchorSet);

        Assert.Equal(
            CanonicalPoleAnchorSetPath,
            leftAnchorSet.ResourcePath);
        Assert.Equal(
            CanonicalPoleAnchorSetPath,
            rightAnchorSet.ResourcePath);
    }

    /// <summary>
    /// Verifies installer-materialised player and NPC arm IK controllers bind to the live target nodes and keep
    /// elbows/poles on the correct avatar side for the compensated reference rig frame.
    /// </summary>
    [Fact]
    public async Task ArmIk_RuntimeInstalledPlayer_UsesReferenceRigFrameForArmPolesAndShoulders()
        => await AssertRuntimeInstalledCharacterUsesReferenceRigFrameForArmPolesAndShoulders(
            PlayerScenePath,
            "Ally player",
            verifyDirectPoleSolve: true);

    /// <summary>
    /// Verifies installer-materialised NPC arm IK controllers bind to the live target nodes and keep elbows/poles on
    /// the correct avatar side for the compensated reference rig frame.
    /// </summary>
    [Fact]
    public async Task ArmIk_RuntimeInstalledNPC_UsesReferenceRigFrameForArmPolesAndShoulders()
        => await AssertRuntimeInstalledCharacterUsesReferenceRigFrameForArmPolesAndShoulders(
            NPCScenePath,
            "npc",
            verifyDirectPoleSolve: false);

    private static async Task AssertRuntimeInstalledCharacterUsesReferenceRigFrameForArmPolesAndShoulders(
        string scenePath,
        string actorLabel,
        bool verifyDirectPoleSolve)
    {
        SceneTree sceneTree = GetSceneTree();
        sceneTree.NodeAdded += BindAmbientArmSession;
        try
        {
            Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(scenePath));
            Assert.Equal(Error.Ok, changeSceneError);
            await WaitForFramesAsync(sceneTree, 2);
        }
        finally
        {
            sceneTree.NodeAdded -= BindAmbientArmSession;
        }

        Node actor = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException($"Expected runtime {actorLabel} scene to become current scene.");

        try
        {
            EnsureCharacterRuntimeInstalled(actor);
            await WaitForFramesAsync(sceneTree, 4);

            Skeleton3D skeleton = actor.GetNode<Skeleton3D>("Female/SOMA/Native/GeneralSkeleton");
            AssertReferenceRigSkeletonLocalFrame(skeleton, actorLabel);

            Node3D leftHandTarget = actor.GetNode<Node3D>("IKTargets/LeftHand");
            Node3D rightHandTarget = actor.GetNode<Node3D>("IKTargets/RightHand");
            Node3D leftPoleTarget = actor.GetNode<Node3D>("IKTargets/LeftElbow");
            Node3D rightPoleTarget = actor.GetNode<Node3D>("IKTargets/RightElbow");
            SkeletonModifier3D leftArmController = actor.GetNode<SkeletonModifier3D>("Female/SOMA/Native/GeneralSkeleton/LeftArmIKController");
            SkeletonModifier3D rightArmController = actor.GetNode<SkeletonModifier3D>("Female/SOMA/Native/GeneralSkeleton/RightArmIKController");
            SkeletonModifier3D leftArmIK = actor.GetNode<SkeletonModifier3D>("Female/SOMA/Native/GeneralSkeleton/LeftArmTwoBoneIKController");
            SkeletonModifier3D rightArmIK = actor.GetNode<SkeletonModifier3D>("Female/SOMA/Native/GeneralSkeleton/RightArmTwoBoneIKController");

            // Drive the installed arm modifiers directly for this regression. Runtime CharacterIK provider stages may
            // intentionally deactivate hands when no XR/NPC provider is present in the test process; the assertion here
            // is the installed controller frame, target binding, and shoulder/pole solve once the hand group is active.
            DisableCharacterIKNode(actor.GetNodeOrNull("VRIK"));
            DisableCharacterIKNode(actor.GetNodeOrNull("CharacterIK"));
            DeactivateRuntimeModifierIfPresent(skeleton, "CharacterIKBeginStage");
            DeactivateRuntimeModifierIfPresent(skeleton, "CharacterIKFootProviderStage");
            DeactivateRuntimeModifierIfPresent(skeleton, "CharacterIKEndStage");
            ActivateRuntimeModifier(leftArmController);
            ActivateRuntimeModifier(rightArmController);
            ActivateRuntimeModifier(leftArmIK);
            ActivateRuntimeModifier(rightArmIK);

            AssertExportedNodeReference(leftArmController, "HandTarget", leftHandTarget, $"{actorLabel} left hand target");
            AssertExportedNodeReference(leftArmController, "PoleTarget", leftPoleTarget, $"{actorLabel} left elbow pole target");
            AssertExportedNodeReference(rightArmController, "HandTarget", rightHandTarget, $"{actorLabel} right hand target");
            AssertExportedNodeReference(rightArmController, "PoleTarget", rightPoleTarget, $"{actorLabel} right elbow pole target");
            AssertArmPoleAnchorSet(leftArmController, $"{actorLabel} left arm controller");
            AssertArmPoleAnchorSet(rightArmController, $"{actorLabel} right arm controller");

            int hipsIdx = RequireBone(skeleton, "Hips");
            int neckIdx = RequireBone(skeleton, "Neck");
            int leftShoulderIdx = RequireBone(skeleton, "LeftShoulder");
            int rightShoulderIdx = RequireBone(skeleton, "RightShoulder");
            int leftUpperArmIdx = RequireBone(skeleton, "LeftUpperArm");
            int rightUpperArmIdx = RequireBone(skeleton, "RightUpperArm");
            int leftLowerArmIdx = RequireBone(skeleton, "LeftLowerArm");
            int rightLowerArmIdx = RequireBone(skeleton, "RightLowerArm");

            Basis bodyBasis = ComputeBodyBasis(skeleton, hipsIdx, neckIdx, leftShoulderIdx, rightShoulderIdx);
            Vector3 bodyRight = bodyBasis.Column0;
            Vector3 bodyUp = bodyBasis.Column1;
            Vector3 bodyForward = bodyBasis.Column2;
            Vector3 leftShoulder = BoneWorldPosition(skeleton, leftUpperArmIdx);
            Vector3 rightShoulder = BoneWorldPosition(skeleton, rightUpperArmIdx);

            // Body-space representative forward reach. In the compensated runtime rig, avatar forward is body +Z
            // (skeleton-local +Z), avatar right is body +X (skeleton-local -X), and left is body -X.
            leftHandTarget.GlobalPosition = leftShoulder + (-0.19f * bodyRight) + (-0.05f * bodyUp) + (0.40f * bodyForward);
            rightHandTarget.GlobalPosition = rightShoulder + (0.19f * bodyRight) + (-0.05f * bodyUp) + (0.40f * bodyForward);
            leftHandTarget.ForceUpdateTransform();
            rightHandTarget.ForceUpdateTransform();

            skeleton.Advance(1.0d / 60.0d);
            await WaitForFramesAsync(sceneTree, 8);
            await WaitForPhysicsFramesAsync(sceneTree, 4);
            await WaitForFramesAsync(sceneTree, 4);

            if (verifyDirectPoleSolve)
            {
                Basis settledBodyBasisInverse = ComputeBodyBasisInverse(skeleton, hipsIdx, neckIdx, leftShoulderIdx, rightShoulderIdx);
                AssertRuntimeArmSide(
                    actorLabel,
                    "left",
                    skeleton,
                    settledBodyBasisInverse,
                    leftPoleTarget,
                    leftHandTarget,
                    leftUpperArmIdx,
                    leftLowerArmIdx,
                    expectedSideSign: -1f);
                AssertRuntimeArmSide(
                    actorLabel,
                    "right",
                    skeleton,
                    settledBodyBasisInverse,
                    rightPoleTarget,
                    rightHandTarget,
                    rightUpperArmIdx,
                    rightLowerArmIdx,
                    expectedSideSign: 1f);
            }
        }
        finally
        {
            _ = sceneTree.ChangeSceneToPacked(null);
            await WaitForNextFrameAsync(sceneTree);
        }
    }

    /// <summary>
    /// Verifies folded/compressed arm reaches enforce the rest-arm-derived elbow pole floor.
    /// </summary>
    [Fact]
    public async Task ArmIk_CompressedFoldedReach_EnforcesRestArmPoleOffsetFloor()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException(
                "Expected verification scene to become current scene.");

        Skeleton3D skeleton = FindFirstSkeleton(sceneRoot)
            ?? throw new Xunit.Sdk.XunitException(
                "Expected at least one Skeleton3D in the verification scene.");

        Node3D leftHandTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(LeftHandTargetPath), exactMatch: false);
        Node3D leftPoleTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(LeftPoleTargetPath), exactMatch: false);
        SkeletonModifier3D leftArmController = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(LeftArmControllerPath), exactMatch: false);

        int leftUpperArmIndex = RequireBone(skeleton, "LeftUpperArm");
        int leftLowerArmIndex = RequireBone(skeleton, "LeftLowerArm");
        int leftHandIndex = RequireBone(skeleton, "LeftHand");

        Vector3 shoulderPosition = BoneWorldPosition(skeleton, leftUpperArmIndex);
        leftHandTarget.GlobalPosition = shoulderPosition + new Vector3(-0.06f, -0.16f, 0.04f);

        for (int settle = 0; settle < 4; settle++)
        {
            _ = await sceneTree.ToSignal(skeleton, Skeleton3D.SignalName.SkeletonUpdated);
        }

        float restArmLength = ComputeRestArmLength(skeleton, leftUpperArmIndex, leftLowerArmIndex, leftHandIndex);
        float currentArmLength = ComputeCurrentArmLength(skeleton, leftHandTarget, leftUpperArmIndex);
        float compressionRatioForPoleFloor = Mathf.Clamp(
            ReadFloatProperty(leftArmController, "CompressionRatioForRestPoleFloor"),
            0.1f,
            1.0f);

        Assert.True(
            currentArmLength <= restArmLength * compressionRatioForPoleFloor,
            "Arm floor assertion requires a compressed arm configuration, but pose was not compressed enough. " +
            $"Current length: {currentArmLength:F4}m, rest length: {restArmLength:F4}m, compression threshold: {restArmLength * compressionRatioForPoleFloor:F4}m.");

        Vector3 solvedShoulderPosition = BoneWorldPosition(skeleton, leftUpperArmIndex);
        Assert.True(
            leftHandTarget.GlobalPosition.Y <= solvedShoulderPosition.Y,
            "Arm floor assertion requires a folded-reach pose (hand at or below shoulder height). " +
            $"Hand Y: {leftHandTarget.GlobalPosition.Y:F4}, shoulder Y: {solvedShoulderPosition.Y:F4}.");

        float minimumPoleOffset = ReadFloatProperty(leftArmController, "MinimumPoleOffset");
        float restArmHalfPoleOffsetMargin = ReadFloatProperty(leftArmController, "RestArmHalfPoleOffsetMargin");
        float expectedFloor = Mathf.Max(minimumPoleOffset, (restArmLength * 0.5f) + restArmHalfPoleOffsetMargin);
        float observedPoleOffset = ComputePoleOffsetDistance(skeleton, leftPoleTarget, leftHandTarget, leftUpperArmIndex);

        Assert.True(
            observedPoleOffset + PoleOffsetFloorToleranceMetres >= expectedFloor,
            "Compressed folded arm pose should enforce the rest-arm-derived elbow pole floor. " +
            $"Observed offset: {observedPoleOffset:F4}m, expected floor: {expectedFloor:F4}m, tolerance: {PoleOffsetFloorToleranceMetres:F4}m.");
    }

    /// <summary>
    /// Verifies folded/compressed safeguarding uses body-local vertical relation when the body is non-upright.
    /// </summary>
    [Fact]
    public async Task ArmIk_CompressedFoldedReachWithInvertedBody_UsesBodyLocalFoldedGateAndEnforcesPoleFloor()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        Node sceneRoot = sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException(
                "Expected verification scene to become current scene.");

        Node3D subject = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull("Subject"), exactMatch: false);
        subject.Rotation = new Vector3(Mathf.Pi, 0f, 0f);

        Skeleton3D skeleton = FindFirstSkeleton(sceneRoot)
            ?? throw new Xunit.Sdk.XunitException(
                "Expected at least one Skeleton3D in the verification scene.");

        Node3D leftHandTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(LeftHandTargetPath), exactMatch: false);
        Node3D leftPoleTarget = Assert.IsType<Node3D>(
            sceneRoot.GetNodeOrNull(LeftPoleTargetPath), exactMatch: false);
        SkeletonModifier3D leftArmController = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(LeftArmControllerPath), exactMatch: false);

        int hipsIndex = RequireBone(skeleton, "Hips");
        int neckIndex = RequireBone(skeleton, "Neck");
        int leftShoulderIndex = RequireBone(skeleton, "LeftShoulder");
        int rightShoulderIndex = RequireBone(skeleton, "RightShoulder");
        int leftUpperArmIndex = RequireBone(skeleton, "LeftUpperArm");
        int leftLowerArmIndex = RequireBone(skeleton, "LeftLowerArm");
        int leftHandIndex = RequireBone(skeleton, "LeftHand");

        for (int settle = 0; settle < 4; settle++)
        {
            _ = await sceneTree.ToSignal(skeleton, Skeleton3D.SignalName.SkeletonUpdated);
        }

        Basis bodyBasis = ComputeBodyBasis(
            skeleton,
            hipsIndex,
            neckIndex,
            leftShoulderIndex,
            rightShoulderIndex);

        Vector3 shoulderPosition = BoneWorldPosition(skeleton, leftUpperArmIndex);
        Vector3 foldedCompressedOffsetBody = new(-0.06f, -0.14f, 0.03f);
        Vector3 foldedCompressedOffsetGlobal = bodyBasis * foldedCompressedOffsetBody;
        leftHandTarget.GlobalPosition = shoulderPosition + foldedCompressedOffsetGlobal;

        for (int settle = 0; settle < 4; settle++)
        {
            _ = await sceneTree.ToSignal(skeleton, Skeleton3D.SignalName.SkeletonUpdated);
        }

        Vector3 solvedShoulderPosition = BoneWorldPosition(skeleton, leftUpperArmIndex);
        Vector3 bodyUp = ComputeBodyBasis(
            skeleton,
            hipsIndex,
            neckIndex,
            leftShoulderIndex,
            rightShoulderIndex).Column1;

        float bodyVerticalDelta = (leftHandTarget.GlobalPosition - solvedShoulderPosition).Dot(bodyUp);
        float worldVerticalDelta = leftHandTarget.GlobalPosition.Y - solvedShoulderPosition.Y;

        Assert.True(
            bodyVerticalDelta <= -0.01f,
            "Regression setup requires folded reach in body-local space (hand below shoulder in body-up projection). " +
            $"Body vertical delta: {bodyVerticalDelta:F4}.");

        Assert.True(
            worldVerticalDelta >= 0.01f,
            "Regression setup must diverge from world-Y gating semantics (hand globally above shoulder). " +
            $"World vertical delta: {worldVerticalDelta:F4}.");

        float restArmLength = ComputeRestArmLength(skeleton, leftUpperArmIndex, leftLowerArmIndex, leftHandIndex);
        float currentArmLength = ComputeCurrentArmLength(skeleton, leftHandTarget, leftUpperArmIndex);
        float compressionRatioForPoleFloor = Mathf.Clamp(
            ReadFloatProperty(leftArmController, "CompressionRatioForRestPoleFloor"),
            0.1f,
            1.0f);

        Assert.True(
            currentArmLength <= restArmLength * compressionRatioForPoleFloor,
            "Regression setup requires compressed arm length so safeguard should be eligible once folded gate passes. " +
            $"Current length: {currentArmLength:F4}m, rest length: {restArmLength:F4}m, compression threshold: {restArmLength * compressionRatioForPoleFloor:F4}m.");

        float minimumPoleOffset = ReadFloatProperty(leftArmController, "MinimumPoleOffset");
        float restArmHalfPoleOffsetMargin = ReadFloatProperty(leftArmController, "RestArmHalfPoleOffsetMargin");
        float expectedFloor = Mathf.Max(minimumPoleOffset, (restArmLength * 0.5f) + restArmHalfPoleOffsetMargin);
        float observedPoleOffset = ComputePoleOffsetDistance(skeleton, leftPoleTarget, leftHandTarget, leftUpperArmIndex);

        Assert.True(
            observedPoleOffset + PoleOffsetFloorToleranceMetres >= expectedFloor,
            "When body-local folded + compressed gates are both true, pole offset floor must be enforced even in non-upright poses. " +
            $"Observed offset: {observedPoleOffset:F4}m, expected floor: {expectedFloor:F4}m, tolerance: {PoleOffsetFloorToleranceMetres:F4}m.");
    }

    private static void AssertArmPole(
        StringBuilder failures,
        Skeleton3D skeleton,
        Basis bodyBasisInverse,
        Node3D poleTarget,
        Node3D handTarget,
        int upperArmIdx,
        int handIdx,
        ExpectedPoleDirection expectedDirection,
        bool isLeftArm,
        string poseSlug)
    {
        string sideLabel = isLeftArm ? "left" : "right";

        Vector3 shoulderPos = BoneWorldPosition(skeleton, upperArmIdx);
        Vector3 midpoint = (shoulderPos + handTarget.GlobalPosition) * 0.5f;
        Vector3 poleDirBody = bodyBasisInverse
            * (poleTarget.GlobalPosition - midpoint).Normalized();

        Vector3 expected = expectedDirection switch
        {
            ExpectedPoleDirection.LaterallyOutward => isLeftArm
                ? new Vector3(-1f, 0f, 0f)
                : new Vector3(1f, 0f, 0f),
            ExpectedPoleDirection.Posterior => new Vector3(0f, 0f, -1f),
            _ => throw new ArgumentOutOfRangeException(
                nameof(expectedDirection), expectedDirection, null),
        };

        float alignment = poleDirBody.Dot(expected);

        if (alignment <= MinimumPoleDirectionAlignment)
        {
            _ = failures.AppendLine(
                $"[{poseSlug}/{sideLabel}] Pole direction alignment {alignment:F3} " +
                $"<= threshold {MinimumPoleDirectionAlignment:F3}. " +
                $"Body-space pole direction: {poleDirBody}, expected: {expected}.");
        }

        // For posterior poles, also verify the pole is actually behind the body (negative Z).
        // A non-negative Z indicates the elbow is bending forward, which is anatomically incorrect
        // for arms extended to the sides.
        if (expectedDirection == ExpectedPoleDirection.Posterior && poleDirBody.Z >= -0.3f)
        {
            _ = failures.AppendLine(
                $"[{poseSlug}/{sideLabel}] Posterior pole direction has Z >= -0.3 " +
                $"(Z={poleDirBody.Z:F3}), indicating forward elbow bend. " +
                $"Body-space pole direction: {poleDirBody}.");
        }

        Vector3 handBonePos = BoneWorldPosition(skeleton, handIdx);
        float handResidual = handBonePos.DistanceTo(handTarget.GlobalPosition);

        if (handResidual >= MaximumHandResidualDistance)
        {
            _ = failures.AppendLine(
                $"[{poseSlug}/{sideLabel}] Hand residual {handResidual:F4}m " +
                $">= tolerance {MaximumHandResidualDistance:F4}m.");
        }
    }

    private static void AssertReferenceRigSkeletonLocalFrame(Skeleton3D skeleton, string actorLabel)
    {
        int hipsIdx = RequireBone(skeleton, "Hips");
        int neckIdx = RequireBone(skeleton, "Neck");
        int leftShoulderIdx = RequireBone(skeleton, "LeftShoulder");
        int rightShoulderIdx = RequireBone(skeleton, "RightShoulder");

        Basis restBodyBasis = ComputeRestBodyBasis(skeleton, hipsIdx, neckIdx, leftShoulderIdx, rightShoulderIdx);

        Assert.True(
            restBodyBasis.Column0.Dot(Vector3.Left) >= 0.9f,
            $"Expected {actorLabel} reference-rig avatar right to resolve to skeleton-local -X. " +
            $"Rest body right column: {restBodyBasis.Column0}.");
        Assert.True(
            restBodyBasis.Column2.Dot(Vector3.Back) >= 0.9f,
            $"Expected {actorLabel} reference-rig avatar forward/body +Z to resolve to skeleton-local +Z. " +
            $"Rest body +Z column: {restBodyBasis.Column2}.");
    }

    private static void AssertRuntimeArmSide(
        string actorLabel,
        string sideLabel,
        Skeleton3D skeleton,
        Basis bodyBasisInverse,
        Node3D poleTarget,
        Node3D handTarget,
        int upperArmIdx,
        int lowerArmIdx,
        float expectedSideSign)
    {
        Vector3 shoulderPos = BoneWorldPosition(skeleton, upperArmIdx);
        Vector3 midpoint = (shoulderPos + handTarget.GlobalPosition) * 0.5f;
        Vector3 poleDirBody = bodyBasisInverse * (poleTarget.GlobalPosition - midpoint).Normalized();
        Vector3 elbowOffsetBody = bodyBasisInverse * (BoneWorldPosition(skeleton, lowerArmIdx) - shoulderPos);

        Assert.True(
            poleDirBody.X * expectedSideSign >= RuntimePoleSideMinimum,
            $"Expected {actorLabel} {sideLabel} elbow pole to stay on the {sideLabel} avatar side in body space. " +
            $"Pole direction body={poleDirBody}, expected side sign={expectedSideSign}.");
        Assert.True(
            elbowOffsetBody.X * expectedSideSign >= RuntimeElbowSideMinimum,
            $"Expected {actorLabel} {sideLabel} lower-arm/elbow pose not to cross shoulders after IK solve. " +
            $"Elbow offset body={elbowOffsetBody}, expected side sign={expectedSideSign}.");
    }

    private static void AssertExportedNodeReference(Node owner, string propertyName, Node expectedNode, string context)
    {
        Variant property = owner.Get(propertyName);
        Assert.Equal(Variant.Type.Object, property.VariantType);
        GodotObject? actual = property.AsGodotObject();
        Assert.NotNull(actual);
        Assert.True(
            expectedNode.GetInstanceId() == actual.GetInstanceId(),
            $"Expected {context} to reference '{expectedNode.GetPath()}', got '{(actual as Node)?.GetPath()}'.");
    }

    private static void AssertArmPoleAnchorSet(Node controller, string context)
    {
        Resource poleAnchorSet = RequirePoleAnchorSetResource((SkeletonModifier3D)controller, context);
        Assert.Equal(CanonicalPoleAnchorSetPath, poleAnchorSet.ResourcePath);
    }

    private static void ActivateRuntimeModifier(SkeletonModifier3D modifier)
    {
        modifier.Active = true;
        modifier.Influence = 1.0f;
    }

    private static void DeactivateRuntimeModifierIfPresent(Skeleton3D skeleton, string modifierName)
    {
        if (skeleton.GetNodeOrNull<SkeletonModifier3D>(modifierName) is not { } modifier)
        {
            return;
        }

        modifier.Active = false;
        modifier.Influence = 0.0f;
    }

    private static void DisableCharacterIKNode(Node? characterIK)
    {
        if (characterIK is null)
        {
            return;
        }

        characterIK.Set("Active", false);
        characterIK.ProcessMode = Node.ProcessModeEnum.Disabled;
    }

    private static Basis ComputeBodyBasisInverse(
        Skeleton3D skeleton,
        int hipsIdx,
        int neckIdx,
        int lShoulderIdx,
        int rShoulderIdx) =>
        ComputeBodyBasis(skeleton, hipsIdx, neckIdx, lShoulderIdx, rShoulderIdx).Inverse();

    private static Basis ComputeBodyBasis(
        Skeleton3D skeleton,
        int hipsIdx,
        int neckIdx,
        int lShoulderIdx,
        int rShoulderIdx)
    {
        Vector3 hipsPos = BoneWorldPosition(skeleton, hipsIdx);
        Vector3 neckPos = BoneWorldPosition(skeleton, neckIdx);
        Vector3 lShoulderPos = BoneWorldPosition(skeleton, lShoulderIdx);
        Vector3 rShoulderPos = BoneWorldPosition(skeleton, rShoulderIdx);

        Vector3 bodyUp = (neckPos - hipsPos).Normalized();
        Vector3 bodyRight = (rShoulderPos - lShoulderPos).Normalized();
        bodyRight = (bodyRight - (bodyRight.Dot(bodyUp) * bodyUp)).Normalized();
        Vector3 bodyForward = bodyRight.Cross(bodyUp);

        Basis bodyBasis = new()
        {
            Column0 = bodyRight,
            Column1 = bodyUp,
            Column2 = -bodyForward,
        };

        return bodyBasis;
    }

    private static Basis ComputeRestBodyBasis(
        Skeleton3D skeleton,
        int hipsIdx,
        int neckIdx,
        int lShoulderIdx,
        int rShoulderIdx)
    {
        Vector3 hipsPos = skeleton.GetBoneGlobalRest(hipsIdx).Origin;
        Vector3 neckPos = skeleton.GetBoneGlobalRest(neckIdx).Origin;
        Vector3 lShoulderPos = skeleton.GetBoneGlobalRest(lShoulderIdx).Origin;
        Vector3 rShoulderPos = skeleton.GetBoneGlobalRest(rShoulderIdx).Origin;

        Vector3 bodyUp = (neckPos - hipsPos).Normalized();
        Vector3 bodyRight = (rShoulderPos - lShoulderPos).Normalized();
        bodyRight = (bodyRight - (bodyRight.Dot(bodyUp) * bodyUp)).Normalized();
        Vector3 bodyForward = bodyRight.Cross(bodyUp);

        return new Basis
        {
            Column0 = bodyRight,
            Column1 = bodyUp,
            Column2 = -bodyForward,
        };
    }

    private static Dictionary<string, Node3D> ResolvePoseMarkers(Node3D handTargetPoses)
    {
        var markers = new Dictionary<string, Node3D>(_poses.Length * 2, StringComparer.Ordinal);

        foreach (PoseDefinition pose in _poses)
        {
            markers[pose.LeftMarkerName] = Assert.IsType<Node3D>(
                handTargetPoses.GetNodeOrNull(pose.LeftMarkerName), exactMatch: false);
            markers[pose.RightMarkerName] = Assert.IsType<Node3D>(
                handTargetPoses.GetNodeOrNull(pose.RightMarkerName), exactMatch: false);
        }

        return markers;
    }

    private static Skeleton3D? FindFirstSkeleton(Node root)
    {
        if (root is Skeleton3D skeleton)
        {
            return skeleton;
        }

        foreach (Node child in root.GetChildren())
        {
            Skeleton3D? found = FindFirstSkeleton(child);

            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static Vector3 BoneWorldPosition(Skeleton3D skeleton, int boneIdx) =>
        skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(boneIdx).Origin;

    private static int RequireBone(Skeleton3D skeleton, string boneName)
    {
        int index = skeleton.FindBone(boneName);

        return index >= 0
            ? index
            : throw new Xunit.Sdk.XunitException(
                $"Expected bone '{boneName}' to exist in skeleton.");
    }

    private static float ReadFloatProperty(Node node, string propertyName)
    {
        Variant propertyValue = node.Get(propertyName);
        return propertyValue.VariantType == Variant.Type.Float
            ? (float)propertyValue.AsDouble()
            : throw new Xunit.Sdk.XunitException(
                $"Expected '{node.Name}' property '{propertyName}' to be a float, but got {propertyValue.VariantType}.");
    }

    private static float ComputePoleOffsetDistance(
        Skeleton3D skeleton,
        Node3D poleTarget,
        Node3D handTarget,
        int upperArmBoneIndex)
    {
        Vector3 shoulderPosition = BoneWorldPosition(skeleton, upperArmBoneIndex);
        Vector3 midpoint = (shoulderPosition + handTarget.GlobalPosition) * 0.5f;
        return poleTarget.GlobalPosition.DistanceTo(midpoint);
    }

    private static float ComputeCurrentArmLength(Skeleton3D skeleton, Node3D handTarget, int upperArmBoneIndex)
    {
        Vector3 shoulderPosition = BoneWorldPosition(skeleton, upperArmBoneIndex);
        return shoulderPosition.DistanceTo(handTarget.GlobalPosition);
    }

    private static float ComputeRestArmLength(
        Skeleton3D skeleton,
        int upperArmBoneIndex,
        int lowerArmBoneIndex,
        int handBoneIndex)
    {
        Vector3 upperArmRestPosition = skeleton.GetBoneGlobalRest(upperArmBoneIndex).Origin;
        Vector3 lowerArmRestPosition = skeleton.GetBoneGlobalRest(lowerArmBoneIndex).Origin;
        Vector3 handRestPosition = skeleton.GetBoneGlobalRest(handBoneIndex).Origin;

        return upperArmRestPosition.DistanceTo(lowerArmRestPosition)
            + lowerArmRestPosition.DistanceTo(handRestPosition);
    }

    private static async Task<(Node SceneRoot, SkeletonModifier3D LeftArmController, SkeletonModifier3D RightArmController)>
        LoadVerificationSceneArmControllersAsync()
    {
        Node sceneRoot = await LoadVerificationSceneAsync();
        SkeletonModifier3D leftArmController = RequireArmController(sceneRoot, LeftArmControllerPath, "left");
        SkeletonModifier3D rightArmController = RequireArmController(sceneRoot, RightArmControllerPath, "right");
        return (sceneRoot, leftArmController, rightArmController);
    }

    private static async Task<Node> LoadVerificationSceneAsync()
    {
        SceneTree sceneTree = GetSceneTree();
        await WaitForFramesAsync(sceneTree, 2);

        Error changeSceneError = sceneTree.ChangeSceneToPacked(LoadPackedScene(VerificationScenePath));
        Assert.Equal(Error.Ok, changeSceneError);

        await WaitForFramesAsync(sceneTree, 2);

        return sceneTree.CurrentScene
            ?? throw new Xunit.Sdk.XunitException(
                "Expected verification scene to become current scene.");
    }

    private static SkeletonModifier3D RequireArmController(Node sceneRoot, string controllerPath, string sideLabel)
    {
        SkeletonModifier3D node = Assert.IsType<SkeletonModifier3D>(
            sceneRoot.GetNodeOrNull(controllerPath), exactMatch: false);

        AssertScriptPath(
            node,
            ArmIKControllerScriptPath,
            $"{sideLabel} arm controller");

        return node;
    }

    private static void AssertTypedPoleAnchorSetConfigured(SkeletonModifier3D controller, string sideLabel) =>
        _ = RequirePoleAnchorSetResource(controller, sideLabel);

    private static Resource RequirePoleAnchorSetResource(SkeletonModifier3D controller, string sideLabel)
    {
        Variant rawPoleAnchorSet = controller.Get("PoleAnchorSet");

        Assert.Equal(
            Variant.Type.Object,
            rawPoleAnchorSet.VariantType);

        GodotObject? rawObject = rawPoleAnchorSet.AsGodotObject();
        Resource anchorSet = Assert.IsType<Resource>(rawObject, exactMatch: false);

        AssertScriptPath(
            anchorSet,
            PoleAnchorSetScriptPath,
            $"{sideLabel} PoleAnchorSet resource");

        Assert.False(
            string.IsNullOrWhiteSpace(anchorSet.ResourcePath),
            $"Expected {sideLabel} PoleAnchorSet resource to have a non-empty resource path.");

        return anchorSet;
    }

    private static void AssertScriptPath(GodotObject objectWithScript, string expectedScriptPath, string context)
    {
        Variant scriptProperty = objectWithScript.Get("script");
        Assert.Equal(Variant.Type.Object, scriptProperty.VariantType);

        Script script = Assert.IsType<Script>(scriptProperty.AsGodotObject(), exactMatch: false);
        Assert.True(
            script.ResourcePath == expectedScriptPath,
            $"Expected {context} script path '{expectedScriptPath}', got '{script.ResourcePath}'.");
    }

    private static long ReadIntProperty(Node node, string propertyName)
    {
        Variant propertyValue = node.Get(propertyName);

        return propertyValue.VariantType == Variant.Type.Int
            ? propertyValue.AsInt64()
            : throw new Xunit.Sdk.XunitException(
                $"Expected '{node.Name}' property '{propertyName}' to be an int, but got {propertyValue.VariantType}.");
    }

    private static Godot.Collections.Array ReadGodotArrayProperty(GodotObject owner, string propertyName)
    {
        Variant propertyValue = owner.Get(propertyName);

        return propertyValue.VariantType == Variant.Type.Array
            ? propertyValue.AsGodotArray()
            : throw new Xunit.Sdk.XunitException(
                $"Expected '{propertyName}' to be an Array, but got {propertyValue.VariantType}.");
    }
}
