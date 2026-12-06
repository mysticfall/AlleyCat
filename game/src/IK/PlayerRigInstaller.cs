using AlleyCat.Core.Installer;
using AlleyCat.IK.Pose;
using AlleyCat.Rigging.Installation;
using AlleyCat.XR.HandTracking;
using Godot;

namespace AlleyCat.IK;

/// <summary>
/// Validates and activates the player-specific VRIK rig copied from the role template.
/// </summary>
[Tool]
[GlobalClass]
public partial class PlayerRigInstaller : CharacterIKSubsystemInstaller
{
    /// <inheritdoc />
    protected override CharacterIK ResolveIKNode(Node targetRoot)
        => !string.IsNullOrWhiteSpace(IKNodeName)
            ? RequireTargetNode<PlayerVRIK>(targetRoot, IKNodeName)
            : FindSingleDescendant<PlayerVRIK>(targetRoot)
            ?? throw new InvalidOperationException(
                $"Player rig installer could not resolve a template-authored {nameof(PlayerVRIK)} under '{targetRoot.GetPath()}'.");

    /// <inheritdoc />
    protected override void ValidateIK(CharacterIK ik)
    {
        base.ValidateIK(ik);

        if (ik is not PlayerVRIK playerVRIK)
        {
            throw new InvalidOperationException($"Player rig installer expected '{ik.GetPath()}' to be a PlayerVRIK node.");
        }

        EnsurePlayerProviderReferences(playerVRIK);
        PoseStateMachine poseStateMachine = playerVRIK.PoseStateMachine
            ?? throw new InvalidOperationException($"Player rig installer requires template-authored '{nameof(PlayerVRIK.PoseStateMachine)}' on '{playerVRIK.GetPath()}'.");
        poseStateMachine.AnimationTree = FindSingleDescendant<AnimationTree>(playerVRIK.GetParent() ?? playerVRIK, required: false)
            ?? poseStateMachine.AnimationTree;
        RequireAssigned(poseStateMachine.AnimationTree, poseStateMachine, nameof(PoseStateMachine.AnimationTree));
        poseStateMachine.RestartCurrentAnimationState();
        _ = poseStateMachine.CallDeferred(PoseStateMachine.MethodName.RestartCurrentAnimationState);

        RequireAssigned(playerVRIK.HeadFallbackIntentProvider, playerVRIK, nameof(PlayerVRIK.HeadFallbackIntentProvider));
        RequireAssigned(playerVRIK.RightHandFallbackIntentProvider, playerVRIK, nameof(PlayerVRIK.RightHandFallbackIntentProvider));
        RequireAssigned(playerVRIK.LeftHandFallbackIntentProvider, playerVRIK, nameof(PlayerVRIK.LeftHandFallbackIntentProvider));
        RequireAssigned(playerVRIK.RightFootFallbackIntentProvider, playerVRIK, nameof(PlayerVRIK.RightFootFallbackIntentProvider));
        RequireAssigned(playerVRIK.LeftFootFallbackIntentProvider, playerVRIK, nameof(PlayerVRIK.LeftFootFallbackIntentProvider));
    }

    private static void EnsurePlayerProviderReferences(PlayerVRIK playerVRIK)
    {
        if (!IsAssigned(playerVRIK.PoseStateMachine))
        {
            playerVRIK.PoseStateMachine = FindDirectChild<PoseStateMachine>(playerVRIK);
        }

        playerVRIK.HeadFallbackIntentProvider = EnsureProvider(
            playerVRIK,
            playerVRIK.HeadFallbackIntentProvider,
            "HeadFallbackIntentProvider");
        playerVRIK.RightHandFallbackIntentProvider = EnsureProvider(
            playerVRIK,
            playerVRIK.RightHandFallbackIntentProvider,
            "RightHandFallbackIntentProvider");
        playerVRIK.LeftHandFallbackIntentProvider = EnsureProvider(
            playerVRIK,
            playerVRIK.LeftHandFallbackIntentProvider,
            "LeftHandFallbackIntentProvider");
        playerVRIK.RightFootFallbackIntentProvider = EnsureProvider(
            playerVRIK,
            playerVRIK.RightFootFallbackIntentProvider,
            "RightFootFallbackIntentProvider");
        playerVRIK.LeftFootFallbackIntentProvider = EnsureProvider(
            playerVRIK,
            playerVRIK.LeftFootFallbackIntentProvider,
            "LeftFootFallbackIntentProvider");

        if (playerVRIK.RightHandIKTargetIntentProvider is HandGrabTargetProvider rightGrabProvider)
        {
            rightGrabProvider.DefaultProvider = playerVRIK.RightHandFallbackIntentProvider;
        }

        if (playerVRIK.LeftHandIKTargetIntentProvider is HandGrabTargetProvider leftGrabProvider)
        {
            leftGrabProvider.DefaultProvider = playerVRIK.LeftHandFallbackIntentProvider;
        }

        if (playerVRIK.HeadFallbackIntentProvider is XRHeadTargetIntentProvider headProvider)
        {
            headProvider.Viewpoint = playerVRIK.Viewpoint;
        }

        if (playerVRIK.RightFootFallbackIntentProvider is AnimationSynchronizedFootTargetProvider rightFootProvider)
        {
            rightFootProvider.FootTarget = playerVRIK.RightFootIKTarget;
        }

        if (playerVRIK.LeftFootFallbackIntentProvider is AnimationSynchronizedFootTargetProvider leftFootProvider)
        {
            leftFootProvider.FootTarget = playerVRIK.LeftFootIKTarget;
        }
    }

    private static IKTargetIntentProvider? EnsureProvider(PlayerVRIK playerVRIK, IKTargetIntentProvider? provider, string providerName)
        => IsAssigned(provider) ? provider : playerVRIK.GetNodeOrNull<IKTargetIntentProvider>(providerName);

    /// <inheritdoc />
    public override SceneInstallationResult Install(RigInstallationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        SceneInstallationResult result = base.Install(context);
        if (!result.Succeeded)
        {
            return result;
        }

        try
        {
            OrderHipReconciliationModifier(context.Skeleton);
            OrderOpticalFingerTrackingModifier(context.Skeleton);
            _ = ResolveIKNode(context.TargetRoot) is PlayerVRIK playerVRIK && playerVRIK.PoseStateMachine is not null
                ? playerVRIK.PoseStateMachine
                : throw new InvalidOperationException("Player rig installer could not resolve template-authored pose state machine after VRIK validation.");

            if (FindSingleDescendant<AnimationTree>(context.TargetRoot, required: false)?.Get("parameters/States/playback").As<AnimationNodeStateMachinePlayback>()
                is AnimationNodeStateMachinePlayback playback)
            {
                playback.Start(StandingPoseState.DefaultAnimationStateName, reset: true);
            }

            return SceneInstallationResult.Successful();
        }
        catch (InvalidOperationException ex)
        {
            return SceneInstallationResult.Failed(ex.Message);
        }
    }

    private static void OrderHipReconciliationModifier(Skeleton3D skeleton)
    {
        Node hipModifier = FindSingleDirectChild<HipReconciliationModifier>(skeleton)
            ?? throw new InvalidOperationException("Player rig installer requires exactly one template-authored hip reconciliation modifier under the skeleton.");
        Node footSync = FindSingleDirectChild<FootTargetSyncController>(skeleton)
            ?? throw new InvalidOperationException("Player rig installer requires exactly one template-authored foot target sync controller under the skeleton.");
        int desiredIndex = footSync.GetIndex() + 1;
        if (hipModifier.GetIndex() != desiredIndex)
        {
            skeleton.MoveChild(hipModifier, desiredIndex);
        }
    }

    private static void OrderOpticalFingerTrackingModifier(Skeleton3D skeleton)
    {
        OpticalFingerTrackingModifier fingerModifier = FindSingleDirectChild<OpticalFingerTrackingModifier>(skeleton)
            ?? throw new InvalidOperationException(
                "Player rig installer requires exactly one template-authored optical finger tracking modifier under the skeleton.");

        ValidateFingerBoneTopology(skeleton);
        ValidateOpticalFingerCalibration(fingerModifier);

        // Optical finger retargeting runs last so no later whole-body modifier can overwrite the tracked fingers.
        int desiredIndex = skeleton.GetChildCount() - 1;
        if (fingerModifier.GetIndex() != desiredIndex)
        {
            skeleton.MoveChild(fingerModifier, desiredIndex);
        }
    }

    private static void ValidateFingerBoneTopology(Skeleton3D skeleton)
    {
        List<string>? missingBones = null;
        foreach (string boneName in OpticalFingerTrackingModifier.CanonicalFingerBoneNames)
        {
            if (skeleton.FindBone(boneName) < 0)
            {
                (missingBones ??= []).Add(boneName);
            }
        }

        if (missingBones is not null)
        {
            throw new InvalidOperationException(
                $"Player rig installer could not resolve {missingBones.Count} canonical finger bones on " +
                $"'{skeleton.GetPath()}': {string.Join(", ", missingBones)}.");
        }
    }

    private static void ValidateOpticalFingerCalibration(OpticalFingerTrackingModifier modifier)
    {
        OpticalFingerTrackingCalibrationProfile profile = modifier.CalibrationProfile
            ?? throw new InvalidOperationException(
                "Player rig installer requires the optical finger tracking modifier to reference a calibration profile.");
        var resolved =
            new ResolvedOpticalFingerCalibration[OpticalFingerTrackingCalibrationProfile.RecordCount];
        bool[] valid = new bool[OpticalFingerTrackingCalibrationProfile.RecordCount];
        var resolvedMetacarpal = new ResolvedThumbMetacarpalCalibration[2];
        if (!profile.TryResolve(resolved, valid, resolvedMetacarpal, out string validationError))
        {
            throw new InvalidOperationException(
                $"Player rig installer requires a complete valid 30-record optical finger calibration profile: {validationError}.");
        }

    }

    private static T? FindSingleDescendant<T>(Node node, bool required = true)
        where T : Node
    {
        T? match = null;
        foreach (T candidate in FindDescendants<T>(node))
        {
            if (match is null)
            {
                match = candidate;
                continue;
            }

            return required
                ? throw new InvalidOperationException($"Player rig installer found multiple {typeof(T).Name} nodes under '{node.GetPath()}'.")
                : null;
        }

        return match;
    }

    private static T? FindSingleDirectChild<T>(Node node)
        where T : Node
    {
        T? match = null;
        foreach (Node child in node.GetChildren())
        {
            if (child is not T candidate)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }
}
