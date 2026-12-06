using AlleyCat.Animations;
using AlleyCat.IK.Pose;
using AlleyCat.Rigging;
using AlleyCat.Rigging.Physics;
using AlleyCat.XR.HandTracking;
using Godot;

namespace AlleyCat.IK;

/// <summary>
/// Reusable provider-driven IK orchestration for humanoid characters.
/// </summary>
[GlobalClass]
public partial class CharacterIK : Node3D
{
    private const int RuntimeBindingWarningAttemptThreshold = 6;

    private Skeleton3D? _skeleton;

    // Runtime setup (activity gates, actuators and stage modifiers) completes separately from node resolution:
    // subclasses may resolve nodes early, for example when binding XR services before the first physics tick.
    private bool _runtimeBindingsInitialised;

    private IKTargetBodyActuator? _headActuator;
    private IKTargetAnimatableActuator? _leftHandActuator;
    private IKTargetAnimatableActuator? _rightHandActuator;
    private IKTargetPipeline? _headTargetPipeline;
    private IKTargetPipeline? _leftHandTargetPipeline;
    private bool _warnedWaitingForBindings;
    private int _runtimeBindingAttempts;
    private StageModifier? _beginStageModifier;
    private FootProviderStageModifier? _footProviderStageModifier;
    private HandAuthorityStageModifier? _handAuthorityStageModifier;
    private StageModifier? _endStageModifier;
    private readonly List<FootTargetSyncController> _footSyncStages = [];
    private readonly List<HipReconciliationModifier> _hipReconciliationModifiers = [];
    private readonly List<SkeletonModifier3D> _lowerLegConsumers = [];
    private IKTargetPipeline? _rightHandTargetPipeline;
    private HandAuthorityState _rightHandAuthority = HandAuthorityState.Animation(LimbSide.Right);
    private HandAuthorityState _leftHandAuthority = HandAuthorityState.Animation(LimbSide.Left);

    private IKTargetActivityGate? _headTargetActivityGate;
    private IKTargetActivityGate? _rightHandTargetActivityGate;
    private IKTargetActivityGate? _leftHandTargetActivityGate;
    private IKTargetActivityGate? _rightFootTargetActivityGate;
    private IKTargetActivityGate? _leftFootTargetActivityGate;
    private FootTargetSyncController? _footTargetSyncStage;

    private Transform3D _viewpointLocalTransform = Transform3D.Identity;
    /// <summary>
    /// Avatar viewpoint marker representing eye-centre in avatar space.
    /// </summary>
    [ExportGroup("Targets")]
    [Export]
    public Marker3D? Viewpoint
    {
        get => field ??= ResolveConventionViewpoint();
        set;
    }

    /// <summary>
    /// Head IK target body.
    /// </summary>
    [Export]
    public CharacterBody3D? HeadIKTarget
    {
        get; set;
    }

    /// <summary>
    /// Virtual head target consumed by downstream IK after optional stage limiting.
    /// </summary>
    [Export]
    public Node3D? HeadIKSolveTarget
    {
        get; set;
    }

    /// <summary>
    /// Right-hand IK target body.
    /// </summary>
    [Export]
    public AnimatableBody3D? RightHandIKTarget
    {
        get; set;
    }

    /// <summary>
    /// Left-hand IK target body.
    /// </summary>
    [Export]
    public AnimatableBody3D? LeftHandIKTarget
    {
        get; set;
    }

    /// <summary>
    /// Right-foot IK target node.
    /// </summary>
    [Export]
    public Node3D? RightFootIKTarget
    {
        get; set;
    }

    /// <summary>
    /// Left-foot IK target node.
    /// </summary>
    [Export]
    public Node3D? LeftFootIKTarget
    {
        get; set;
    }

    /// <summary>
    /// Physical rig that owns the skeleton driven by IK modifiers and generated body proxy collision integration.
    /// </summary>
    [ExportGroup("Rig Dependencies")]
    [Export]
    public DynamicPhysicalRig? PhysicalRig
    {
        get => field ??= ResolveConventionPhysicalRig();
        set;
    }

    /// <summary>
    /// Provider driving the head target and head/neck modifier influence.
    /// </summary>
    [ExportGroup("Providers")]
    [Export]
    public IKTargetIntentProvider? HeadTargetIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Provider driving the right-hand target and right arm modifier influence.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? RightHandIKTargetIntentProvider
    {
        get => field ??= GetNodeOrNull<IKTargetIntentProvider>("RightHandGrabProvider");
        set;
    }

    /// <summary>
    /// Optional contributors applied to the right-hand source intent before physical actuation.
    /// </summary>
    public IIKTargetContributor[] RightHandIKTargetContributors { get; set; } = [];

    /// <summary>
    /// Optional contributors applied to the left-hand source intent before physical actuation.
    /// </summary>
    public IIKTargetContributor[] LeftHandIKTargetContributors { get; set; } = [];

    /// <summary>
    /// Provider driving the left-hand target and left arm modifier influence.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? LeftHandIKTargetIntentProvider
    {
        get => field ??= GetNodeOrNull<IKTargetIntentProvider>("LeftHandGrabProvider");
        set;
    }

    /// <summary>
    /// Provider driving the right-foot target and right leg modifier influence.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? RightFootTargetIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Provider driving the left-foot target and left leg modifier influence.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? LeftFootTargetIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Optional fallback provider for the head when no explicit head provider is assigned.
    /// </summary>
    [ExportGroup("Fallbacks")]
    [Export]
    public IKTargetIntentProvider? HeadFallbackIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Optional fallback provider for the right hand when no explicit right-hand provider is assigned.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? RightHandFallbackIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Optional fallback provider for the left hand when no explicit left-hand provider is assigned.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? LeftHandFallbackIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Optional fallback provider for the right foot when no explicit right-foot provider is assigned.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? RightFootFallbackIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Optional fallback provider for the left foot when no explicit left-foot provider is assigned.
    /// </summary>
    [Export]
    public IKTargetIntentProvider? LeftFootFallbackIntentProvider
    {
        get; set;
    }

    /// <summary>
    /// Modifiers controlled by the effective head provider influence.
    /// </summary>
    [ExportGroup("Modifiers")]
    [Export]
    public SkeletonModifier3D[] HeadModifierGroup { get; set; } = [];

    /// <summary>
    /// Modifiers controlled by the effective right-hand provider influence.
    /// </summary>
    [Export]
    public SkeletonModifier3D[] RightHandModifierGroup { get; set; } = [];

    /// <summary>
    /// Modifiers controlled by the effective left-hand provider influence.
    /// </summary>
    [Export]
    public SkeletonModifier3D[] LeftHandModifierGroup { get; set; } = [];

    /// <summary>
    /// Modifiers controlled by the effective right-foot provider influence.
    /// </summary>
    [Export]
    public SkeletonModifier3D[] RightFootModifierGroup { get; set; } = [];

    /// <summary>
    /// Modifiers controlled by the effective left-foot provider influence.
    /// </summary>
    [Export]
    public SkeletonModifier3D[] LeftFootModifierGroup { get; set; } = [];

    /// <summary>
    /// Maximum follow speed for the head target body.
    /// </summary>
    [ExportGroup("Head Settings")]
    [Export]
    public float HeadTargetMaximumSpeed { get; set; } = 32.0f;

    /// <summary>
    /// Maximum follow speed for each hand target body.
    /// </summary>
    [ExportGroup("Hand Settings")]
    [Export]
    public float HandTargetMaximumSpeed { get; set; } = 28.0f;

    /// <summary>
    /// Position-error gain for hand actuator translation while using body-based hand targets.
    /// </summary>
    [Export]
    public float HandTargetPositionResponsiveness { get; set; } = 14.0f;

    /// <summary>
    /// Maximum hand actuator acceleration while using body-based hand targets.
    /// </summary>
    [Export]
    public float HandTargetMaximumAcceleration { get; set; } = 48.0f;

    /// <summary>
    /// Distance within which hand actuators progressively ease into their final settle movement.
    /// </summary>
    [Export]
    public float HandTargetSettleDistance { get; set; } = 0.03f;

    /// <summary>
    /// Rotation-error gain for hand actuator orientation smoothing.
    /// </summary>
    [Export]
    public float HandTargetRotationResponsiveness { get; set; } = 24.0f;

    /// <summary>
    /// Collision mask narrowing the query for explicit hand physical interaction with dynamic rigid bodies;
    /// receiver eligibility itself rides the generic contact-receiver group.
    /// </summary>
    [ExportGroup("Hand Collision")]
    [Export]
    public uint HandPhysicalInteractionCollisionMask { get; set; } = uint.MaxValue;

    /// <summary>
    /// Minimum approach speed before a hand impact impulse may fire.
    /// </summary>
    [Export]
    public float HandImpactApproachSpeedThreshold
    {
        get; set;
    } =
        HandPhysicalInteractionChannel.DefaultImpactApproachSpeedThreshold;

    /// <summary>
    /// Impact impulse gain applied per metre-per-second of hand approach speed.
    /// </summary>
    [Export]
    public float HandImpactImpulsePerSpeed
    {
        get; set;
    } =
        HandPhysicalInteractionChannel.DefaultImpactImpulsePerSpeed;

    /// <summary>
    /// Maximum impact impulse magnitude applied by the hand interaction channel.
    /// </summary>
    [Export]
    public float HandImpactImpulseCap
    {
        get; set;
    } =
        HandPhysicalInteractionChannel.DefaultImpactImpulseCap;

    /// <summary>
    /// Minimum pressing speed before the sustained hand push channel may fire.
    /// </summary>
    [Export]
    public float HandSustainedPushSpeedThreshold
    {
        get; set;
    } =
        HandPhysicalInteractionChannel.DefaultSustainedPushSpeedThreshold;

    /// <summary>
    /// Sustained push-force gain applied per metre-per-second of hand pressing speed.
    /// </summary>
    [Export]
    public float HandSustainedForcePerSpeed
    {
        get; set;
    } =
        HandPhysicalInteractionChannel.DefaultSustainedForcePerSpeed;

    /// <summary>
    /// Maximum sustained push-force magnitude applied by the hand interaction channel.
    /// </summary>
    [Export]
    public float HandSustainedForceCap
    {
        get; set;
    } =
        HandPhysicalInteractionChannel.DefaultSustainedForceCap;

    /// <summary>
    /// When true, enables IK processing. When false, skips provider target updates.
    /// </summary>
    [ExportGroup("General")]
    [Export]
    public bool Active { get; set; } = true;

    /// <summary>
    /// Resolved head-bone index for compensation calculations.
    /// </summary>
    public int HeadBoneIndex { get; private set; } = -1;

    /// <summary>
    /// Number of physics-timed actuator update ticks executed since startup.
    /// </summary>
    public ulong PhysicsActuatorTickCount
    {
        get; private set;
    }

    /// <summary>
    /// Clears cached runtime bindings after installer-driven exported references are rebound.
    /// </summary>
    public void ResetRuntimeBindings()
    {
        RemoveOwnedStageModifier(_beginStageModifier);
        RemoveOwnedStageModifier(_footProviderStageModifier);
        RemoveOwnedStageModifier(_handAuthorityStageModifier);
        RemoveOwnedStageModifier(_endStageModifier);
        _beginStageModifier = null;
        _footProviderStageModifier = null;
        _handAuthorityStageModifier = null;
        _endStageModifier = null;
        _footSyncStages.Clear();
        _hipReconciliationModifiers.Clear();
        _lowerLegConsumers.Clear();

        _runtimeBindingsInitialised = false;
        _skeleton = null;
        _headActuator = null;
        _leftHandActuator = null;
        _rightHandActuator = null;
        _headTargetPipeline = null;
        _leftHandTargetPipeline = null;
        _rightHandTargetPipeline = null;
        _headTargetActivityGate = null;
        _rightHandTargetActivityGate = null;
        _leftHandTargetActivityGate = null;
        _rightFootTargetActivityGate = null;
        _leftFootTargetActivityGate = null;
        _rightHandAuthority = HandAuthorityState.Animation(LimbSide.Right);
        _leftHandAuthority = HandAuthorityState.Animation(LimbSide.Left);
        _footTargetSyncStage = null;
        ResolvedViewpoint = null;
        ResolvedHeadIKTarget = null;
        ResolvedHeadIKSolveTarget = null;
        ResolvedRightHandIKTarget = null;
        ResolvedLeftHandIKTarget = null;
        ResolvedRightFootIKTarget = null;
        ResolvedLeftFootIKTarget = null;
        HeadBoneIndex = -1;
        _viewpointLocalTransform = Transform3D.Identity;
        ViewpointLocalInverseTransform = Transform3D.Identity;
    }

    /// <summary>
    /// Last debug snapshot for the right-hand target pipeline.
    /// </summary>
    public IKTargetPipelineResult RightHandTargetPipelineDebugState
    {
        get; private set;
    } = new(
        Transform3D.Identity,
        Transform3D.Identity,
        Transform3D.Identity,
        IKTargetPipelineFeedback.FromTargets(Transform3D.Identity, Transform3D.Identity, "Inactive"));

    /// <summary>
    /// Last debug snapshot for the left-hand target pipeline.
    /// </summary>
    public IKTargetPipelineResult LeftHandTargetPipelineDebugState
    {
        get; private set;
    } = new(
        Transform3D.Identity,
        Transform3D.Identity,
        Transform3D.Identity,
        IKTargetPipelineFeedback.FromTargets(Transform3D.Identity, Transform3D.Identity, "Inactive"));

    /// <summary>
    /// Last debug snapshot for the head target pipeline.
    /// </summary>
    public IKTargetPipelineResult HeadTargetPipelineDebugState
    {
        get; private set;
    } = new(
        Transform3D.Identity,
        Transform3D.Identity,
        Transform3D.Identity,
        IKTargetPipelineFeedback.FromTargets(Transform3D.Identity, Transform3D.Identity, "Inactive"));

    /// <summary>
    /// Viewpoint marker resolved from exports or scene structure.
    /// </summary>
    protected Marker3D? ResolvedViewpoint
    {
        get; private set;
    }

    /// <summary>
    /// Head IK target resolved from exports or scene structure.
    /// </summary>
    protected CharacterBody3D? ResolvedHeadIKTarget
    {
        get; private set;
    }
    /// <summary>
    /// Head solve target resolved from exports or scene structure.
    /// </summary>
    protected Node3D? ResolvedHeadIKSolveTarget
    {
        get; private set;
    }
    /// <summary>
    /// Right-hand IK target resolved from exports or scene structure.
    /// </summary>
    protected AnimatableBody3D? ResolvedRightHandIKTarget
    {
        get; private set;
    }
    /// <summary>
    /// Left-hand IK target resolved from exports or scene structure.
    /// </summary>
    protected AnimatableBody3D? ResolvedLeftHandIKTarget
    {
        get; private set;
    }
    /// <summary>
    /// Right-foot IK target resolved from exports or scene structure.
    /// </summary>
    protected Node3D? ResolvedRightFootIKTarget
    {
        get; private set;
    }
    /// <summary>
    /// Left-foot IK target resolved from exports or scene structure.
    /// </summary>
    protected Node3D? ResolvedLeftFootIKTarget
    {
        get; private set;
    }
    /// <summary>
    /// Viewpoint transform relative to the head attachment.
    /// </summary>
    protected Transform3D ViewpointLocalTransform => _viewpointLocalTransform;
    /// <summary>
    /// Inverse viewpoint transform relative to the head attachment.
    /// </summary>
    protected Transform3D ViewpointLocalInverseTransform { get; private set; } = Transform3D.Identity;

    /// <inheritdoc />
    public override void _Ready()
    {
        base._Ready();
        if (!IsInsideTree())
        {
            _ = TryInitialiseRuntimeBindings();
        }
    }

    /// <inheritdoc />
    public override void _PhysicsProcess(double delta)
    {
        if (delta <= 0d)
        {
            return;
        }

        if (!_runtimeBindingsInitialised && !TryInitialiseRuntimeBindings())
        {
            return;
        }

        UpdatePhysicalActuators(delta);
    }

    private bool TryInitialiseRuntimeBindings()
    {
        try
        {
            EnsureResolvedNodes();
            EnsureTargetActivityGates();
            EnsureActuators();
            EnsureStageModifiers();

            _runtimeBindingsInitialised = true;
            _warnedWaitingForBindings = false;
            _runtimeBindingAttempts = 0;
            SetPhysicsProcess(true);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            if (!IsInsideTree())
            {
                throw;
            }

            _runtimeBindingAttempts++;
            if (!_warnedWaitingForBindings && _runtimeBindingAttempts >= RuntimeBindingWarningAttemptThreshold)
            {
                GD.PushWarning($"{GetType().Name} '{Name}' is waiting for runtime IK bindings: {ex.Message}");
                _warnedWaitingForBindings = true;
            }

            SetPhysicsProcess(true);
            return false;
        }
    }

    /// <summary>
    /// Determines whether provider-driven stage target orchestration should run.
    /// </summary>
    protected virtual bool CanProcessProviderTargets => true;

    /// <summary>
    /// Determines whether physics-timed hand target actuators should run.
    /// </summary>
    protected virtual bool CanProcessPhysicalActuators => CanProcessProviderTargets;

    /// <summary>
    /// Runs before provider target pipelines are updated.
    /// </summary>
    protected virtual void BeforeProviderTargetProcessing()
    {
    }

    /// <summary>
    /// Runs after provider target pipelines are updated in the begin stage.
    /// </summary>
    protected virtual void AfterProviderTargetProcessing(Skeleton3D skeleton, double delta)
    {
    }

    /// <summary>
    /// Runs at the end of skeleton modifier stage processing.
    /// </summary>
    protected virtual void AfterEndStage(Skeleton3D skeleton, double delta)
    {
    }

    /// <summary>
    /// Runs immediately before physics-timed hand target actuators move their bodies.
    /// </summary>
    protected virtual void BeforeHandTargetActuators()
    {
    }

    /// <summary>
    /// Returns the head target used when no explicit or fallback head provider is configured.
    /// </summary>
    protected virtual Transform3D GetDefaultHeadTargetTransform()
        => ResolvedHeadIKTarget?.GlobalTransform ?? Transform3D.Identity;

    /// <summary>
    /// Allows subclasses to resolve additional nodes after the shared skeleton is available.
    /// </summary>
    protected virtual void EnsureSubclassResolvedNodes(Skeleton3D skeleton)
    {
    }

    /// <summary>
    /// Returns the resolved skeleton or fails when resolution has not completed.
    /// </summary>
    protected Skeleton3D GetResolvedSkeleton()
        => _skeleton ?? throw new InvalidOperationException($"{GetType().Name} skeleton not resolved before use.");

    /// <summary>
    /// Resolves exported or portable convention-based target, modifier, and physical-rig-owned skeleton nodes.
    /// </summary>
    protected void EnsureResolvedNodes()
    {
        if (_skeleton is not null)
        {
            return;
        }

        ResolvedViewpoint = RequireExportedReference(
            Viewpoint,
            nameof(Viewpoint),
            "assign the avatar eye-centre marker or install a character module that binds it");
        ResolvedHeadIKTarget = HeadIKTarget ?? RequireConventionTargetNode<CharacterBody3D>("IKTargets/Head", nameof(HeadIKTarget));
        ResolvedHeadIKSolveTarget = HeadIKSolveTarget ?? RequireConventionTargetNode<Node3D>("IKTargets/HeadSolve", nameof(HeadIKSolveTarget));
        ResolvedRightHandIKTarget = RightHandIKTarget ?? RequireConventionTargetNode<AnimatableBody3D>("IKTargets/RightHand", nameof(RightHandIKTarget));
        ResolvedLeftHandIKTarget = LeftHandIKTarget ?? RequireConventionTargetNode<AnimatableBody3D>("IKTargets/LeftHand", nameof(LeftHandIKTarget));
        ResolvedRightFootIKTarget = RightFootIKTarget ?? ResolveConventionTargetNode<Node3D>("IKTargets/RightFoot");
        ResolvedLeftFootIKTarget = LeftFootIKTarget ?? ResolveConventionTargetNode<Node3D>("IKTargets/LeftFoot");
        _skeleton = ResolveDrivenSkeleton();
        EnsureDefaultModifierGroups(_skeleton);
        EnsureSubclassResolvedNodes(_skeleton);

        HeadBoneIndex = _skeleton.FindBone("Head");
        if (HeadBoneIndex < 0)
        {
            throw new InvalidOperationException($"Unable to resolve Head bone on skeleton '{_skeleton.Name}'.");
        }

        _viewpointLocalTransform = ResolvedViewpoint.Transform;
        ViewpointLocalInverseTransform = _viewpointLocalTransform.Inverse();
    }

    private Skeleton3D ResolveDrivenSkeleton()
    {
        DynamicPhysicalRig physicalRig = RequireExportedReference(
            PhysicalRig,
            nameof(PhysicalRig),
            "assign the generated dynamic physical rig or install a character module that binds it");

        return physicalRig.TargetSkeleton
            ?? (physicalRig.GetParent() is Skeleton3D parentSkeleton
            ? parentSkeleton
            : throw new InvalidOperationException(
                $"{GetType().Name} '{Name}' requires {nameof(PhysicalRig)} '{physicalRig.Name}' to have either an explicit {nameof(DynamicPhysicalRig.TargetSkeleton)} or a parent {nameof(Skeleton3D)}."));
    }

    private DynamicPhysicalRig? ResolveConventionPhysicalRig()
    {
        Node? root = GetParent();
        if (root is null || !IsInstanceValid(root))
        {
            return null;
        }

        Skeleton3D? skeleton = ResolveSingleSkeleton(root);
        return skeleton?.GetNodeOrNull<DynamicPhysicalRig>("DynamicPhysicalRig");
    }

    private T RequireConventionTargetNode<T>(string path, string propertyName)
        where T : Node
        => ResolveConventionTargetNode<T>(path)
            ?? throw new InvalidOperationException(
                $"{GetType().Name} '{Name}' requires exported {propertyName} to be assigned; assign '{path}' under the character root or install a character module that binds it.");

    private T? ResolveConventionTargetNode<T>(string path)
        where T : Node
    {
        Node? root = GetParent();
        T? rootNode = root is null || !IsInstanceValid(root) ? null : root.GetNodeOrNull<T>(path);
        return rootNode ?? GetNodeOrNull<T>(path);
    }

    private Marker3D? ResolveConventionViewpoint()
    {
        Node? root = GetParent();
        if (root is null || !IsInstanceValid(root))
        {
            return null;
        }

        Skeleton3D? skeleton = ResolveSingleSkeleton(root);
        return skeleton?.GetNodeOrNull<Marker3D>("Head/Viewpoint");
    }

    private static Skeleton3D? ResolveSingleSkeleton(Node root)
    {
        Skeleton3D? match = null;
        foreach (Node child in root.GetChildren())
        {
            if (child is Skeleton3D skeleton)
            {
                if (match is not null)
                {
                    return null;
                }

                match = skeleton;
            }

            Skeleton3D? childMatch = ResolveSingleSkeleton(child);
            if (childMatch is null)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = childMatch;
        }

        return match;
    }

    private TNode RequireExportedReference<TNode>(TNode? node, string propertyName, string authoringAction)
        where TNode : Node
        => node ?? throw new InvalidOperationException(
            $"{GetType().Name} '{Name}' requires exported {propertyName} to be assigned; {authoringAction}.");

    /// <summary>
    /// Applies runtime binding to all configured fallback providers.
    /// </summary>
    protected void ConfigureFallbackProviders(Action<IKTargetIntentProvider> configureProvider)
    {
        ConfigureFallbackProvider(HeadFallbackIntentProvider, configureProvider);
        ConfigureFallbackProvider(RightHandFallbackIntentProvider, configureProvider);
        ConfigureFallbackProvider(LeftHandFallbackIntentProvider, configureProvider);
        ConfigureFallbackProvider(RightFootFallbackIntentProvider, configureProvider);
        ConfigureFallbackProvider(LeftFootFallbackIntentProvider, configureProvider);
    }

    private static void ConfigureFallbackProvider(
        IKTargetIntentProvider? fallbackProvider,
        Action<IKTargetIntentProvider> configureProvider)
    {
        if (fallbackProvider is not null && IsInstanceValid(fallbackProvider))
        {
            configureProvider(fallbackProvider);
        }
    }

    /// <summary>
    /// Applies the head solve target transform for the current skeleton modifier stage.
    /// </summary>
    protected void ApplyHeadSolveTargetTransform(Transform3D? limitedHeadTargetTransform)
    {
        if (ResolvedHeadIKSolveTarget is null || ResolvedHeadIKTarget is null)
        {
            return;
        }

        SetWorldTransform(ResolvedHeadIKSolveTarget, limitedHeadTargetTransform ?? GetWorldTransform(ResolvedHeadIKTarget));
    }

    /// <summary>
    /// Builds the current head target transform and applies head modifier influence.
    /// </summary>
    protected Transform3D BuildHeadTargetTransform()
        => BuildHeadTargetFollowState().WorldTransform;

    private IKTargetFollowState BuildHeadTargetFollowState()
    {
        if (HeadTargetIntentProvider is not null || HeadFallbackIntentProvider is not null)
        {
            IKTargetIntent intent = ResolveTargetIntent(
                HeadTargetIntentProvider,
                HeadFallbackIntentProvider,
                ResolvedHeadIKTarget?.GlobalTransform ?? Transform3D.Identity);
            float influence = ApplyModifierInfluence(intent, null, HeadModifierGroup);
            bool active = influence > 0.0f;
            _headTargetActivityGate?.Apply(active);
            Transform3D currentTargetTransform = ResolvedHeadIKTarget?.GlobalTransform ?? Transform3D.Identity;
            return new IKTargetFollowState(active ? intent.WorldTransform : currentTargetTransform, active);
        }

        _ = ApplyModifierInfluence(new IKTargetIntent(GetDefaultHeadTargetTransform(), 0.0f), null, HeadModifierGroup);
        _headTargetActivityGate?.Apply(active: false);
        return new IKTargetFollowState(GetDefaultHeadTargetTransform(), active: false);
    }

    /// <summary>
    /// Builds the current right-hand target transform and applies right-hand modifier influence.
    /// </summary>
    protected Transform3D BuildRightHandTargetTransform()
    {
        return BuildHandTargetTransform(
            RightHandIKTargetIntentProvider,
            RightHandFallbackIntentProvider,
            ResolvedRightHandIKTarget,
            RightHandModifierGroup,
            LimbSide.Right);
    }

    /// <summary>
    /// Builds the current left-hand target transform and applies left-hand modifier influence.
    /// </summary>
    protected Transform3D BuildLeftHandTargetTransform()
    {
        return BuildHandTargetTransform(
            LeftHandIKTargetIntentProvider,
            LeftHandFallbackIntentProvider,
            ResolvedLeftHandIKTarget,
            LeftHandModifierGroup,
            LimbSide.Left);
    }

    private Transform3D BuildHandTargetTransform(
        IKTargetIntentProvider? provider,
        IKTargetIntentProvider? fallbackProvider,
        AnimatableBody3D? target,
        SkeletonModifier3D[] modifierGroup,
        LimbSide side)
        => BuildHandTargetFollowState(provider, fallbackProvider, target, modifierGroup, side).WorldTransform;

    private IKTargetFollowState BuildRightHandTargetFollowState()
        => BuildHandTargetFollowState(
            RightHandIKTargetIntentProvider,
            RightHandFallbackIntentProvider,
            ResolvedRightHandIKTarget,
            RightHandModifierGroup,
            LimbSide.Right);

    private IKTargetFollowState BuildLeftHandTargetFollowState()
    {
        return BuildHandTargetFollowState(
            LeftHandIKTargetIntentProvider,
            LeftHandFallbackIntentProvider,
            ResolvedLeftHandIKTarget,
            LeftHandModifierGroup,
            LimbSide.Left);
    }

    private IKTargetFollowState BuildHandTargetFollowState(
        IKTargetIntentProvider? provider,
        IKTargetIntentProvider? fallbackProvider,
        AnimatableBody3D? target,
        SkeletonModifier3D[] modifierGroup,
        LimbSide side)
    {
        Transform3D currentTargetTransform = target?.GlobalTransform ?? Transform3D.Identity;
        IKTargetActivityGate? targetActivityGate = ResolveHandTargetActivityGate(target);
        if (provider is null && fallbackProvider is null)
        {
            PublishHandAuthority(side, HandAuthorityState.Animation(side));
            _ = ApplyModifierInfluence(new IKTargetIntent(currentTargetTransform, 0.0f), modifierGroup);
            targetActivityGate?.Apply(active: false);
            return new IKTargetFollowState(currentTargetTransform, active: false);
        }

        if (provider is not null && IsInstanceValid(provider))
        {
            IKTargetIntent providerIntent = provider.GetTargetIntent();
            PublishHandAuthority(side, WithInfluence(ResolveHandAuthority(side, provider, providerIntent), providerIntent));
            float influence = ApplyModifierInfluence(providerIntent, modifierGroup);
            bool active = influence > 0.0f;
            targetActivityGate?.Apply(active);
            return new IKTargetFollowState(active ? providerIntent.WorldTransform : currentTargetTransform, active);
        }

        if (fallbackProvider is not null && IsInstanceValid(fallbackProvider))
        {
            IKTargetIntent fallbackIntent = fallbackProvider.GetTargetIntent();
            PublishHandAuthority(side, WithInfluence(ResolveHandAuthority(side, fallbackProvider, fallbackIntent), fallbackIntent));
            float influence = ApplyModifierInfluence(fallbackIntent, modifierGroup);
            bool active = influence > 0.0f;
            targetActivityGate?.Apply(active);
            return new IKTargetFollowState(active ? fallbackIntent.WorldTransform : currentTargetTransform, active);
        }

        PublishHandAuthority(side, HandAuthorityState.Animation(side));
        targetActivityGate?.Apply(active: false);
        return new IKTargetFollowState(currentTargetTransform, active: false);
    }

    private void PublishHandAuthority(LimbSide side, HandAuthorityState next)
    {
        HandAuthorityState current = side == LimbSide.Right ? _rightHandAuthority : _leftHandAuthority;
        next = next with
        {
            Epoch = current.Kind != next.Kind || current.SourceIdentity != next.SourceIdentity
                ? current.Epoch + 1
                : current.Epoch,
        };

        if (side == LimbSide.Right)
        {
            _rightHandAuthority = next;
        }
        else
        {
            _leftHandAuthority = next;
        }
    }

    private static HandAuthorityState ResolveHandAuthority(
        LimbSide side,
        IKTargetIntentProvider provider,
        IKTargetIntent intent)
        => !IsFinite(intent.DesiredInfluence) || intent.DesiredInfluence <= 0.0f
            ? HandAuthorityState.Animation(side)
            : ResolveReadyHandAuthority(side, provider, intent);

    private static HandAuthorityState ResolveReadyHandAuthority(
        LimbSide side,
        IKTargetIntentProvider provider,
        IKTargetIntent intent)
        => provider switch
        {
            HandGrabTargetProvider { IsGrabOverrideActive: true } grabProvider
                => new HandAuthorityState(ForearmTwistAuthorityKind.Grab, GetSourceIdentity(grabProvider), 0),
            HandGrabTargetProvider { DefaultProvider: { } defaultProvider } when IsInstanceValid(defaultProvider)
                => ResolveHandAuthority(side, defaultProvider, intent),
            XRHandPoseTargetProvider xrProvider when xrProvider.ResolvedSource is
            {
                SelectedMode: XRHandTrackingMode.Optical,
                IsWristFrozen: true,
            }
                => new HandAuthorityState(ForearmTwistAuthorityKind.FrozenTracking, GetSourceIdentity(provider), 0),
            _ => new HandAuthorityState(ForearmTwistAuthorityKind.IKProvider, GetSourceIdentity(provider), 0),
        };

    private static HandAuthorityState WithInfluence(HandAuthorityState authority, IKTargetIntent intent)
        => authority with
        {
            Influence = Mathf.Clamp(intent.DesiredInfluence, 0.0f, 1.0f),
        };

    private static ulong GetSourceIdentity(Node provider) => provider.GetInstanceId();

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private IKTargetActivityGate? ResolveHandTargetActivityGate(AnimatableBody3D? target)
    {
        return target is not null && ReferenceEquals(target, ResolvedRightHandIKTarget)
            ? _rightHandTargetActivityGate
            : target is not null && ReferenceEquals(target, ResolvedLeftHandIKTarget)
            ? _leftHandTargetActivityGate
            : null;
    }

    private ulong _headBeginSequence;

    private void OnBeginStage(double delta)
    {
        ApplyHeadSolveTargetTransform(limitedHeadTargetTransform: null);

        if (!Active || !CanProcessProviderTargets)
        {
            return;
        }

        BeforeProviderTargetProcessing();
        IKTargetIntentProvider? headProvider = ResolveValidTargetIntentProvider(HeadTargetIntentProvider, HeadFallbackIntentProvider);
        if (headProvider is IIKBeginEvaluable evaluable)
        {
            evaluable.EvaluateAtBegin(GetResolvedSkeleton(), delta, ++_headBeginSequence);
        }

        HeadTargetPipelineDebugState = _headTargetPipeline?.Run(delta) ?? HeadTargetPipelineDebugState;
        ApplyHeadSolveTargetTransform(limitedHeadTargetTransform: null);
        AfterProviderTargetProcessing(GetResolvedSkeleton(), delta);
    }

    /// <summary>Unmodified supplied modifier delta at the most recent foot-provider stage entry.</summary>
    internal double LastFootProviderStageDeltaSeconds
    {
        get; private set;
    }

    /// <summary>Lifetime stage entries, including entries refused by the existing activity gates.</summary>
    internal ulong FootProviderStageInvocationCount
    {
        get; private set;
    }

    private void OnFootProviderStage(double delta)
    {
        LastFootProviderStageDeltaSeconds = delta;
        FootProviderStageInvocationCount++;
        if (!Active || !CanProcessProviderTargets)
        {
            return;
        }

        using FootTargetResolutionStage.Scope stage = FootTargetResolutionStage.Enter(GetResolvedSkeleton());
        ApplyFootTargetProviders();
    }

    private void OnEndStage(double delta)
    {
        if (!Active || !CanProcessProviderTargets)
        {
            return;
        }

        AfterEndStage(GetResolvedSkeleton(), delta);
    }

    private void UpdatePhysicalActuators(double delta)
    {
        if (!Active || !CanProcessPhysicalActuators)
        {
            return;
        }

        BeforeProviderTargetProcessing();
        // The canonical source-sampling epoch: simulation-driven providers advance exactly once per
        // authoritative physics-actuation tick, after the XR origin reset and before the pipelines sample
        // source intent. Consumers read the captured epoch snapshot instead of
        // phase-dependent global transforms.
        AdvanceSimulationDrivenProviders(delta);
        BeforeHandTargetActuators();
        PhysicsActuatorTickCount += 1;
        RightHandTargetPipelineDebugState = _rightHandTargetPipeline?.Run(delta) ?? RightHandTargetPipelineDebugState;
        LeftHandTargetPipelineDebugState = _leftHandTargetPipeline?.Run(delta) ?? LeftHandTargetPipelineDebugState;
    }

    private void AdvanceSimulationDrivenProviders(double delta)
    {
        AdvanceSimulationDrivenProvider(RightHandIKTargetIntentProvider, RightHandFallbackIntentProvider, delta);
        AdvanceSimulationDrivenProvider(LeftHandIKTargetIntentProvider, LeftHandFallbackIntentProvider, delta);
        AdvanceSimulationDrivenProvider(HeadTargetIntentProvider, HeadFallbackIntentProvider, delta);
    }

    private static void AdvanceSimulationDrivenProvider(
        IKTargetIntentProvider? provider,
        IKTargetIntentProvider? fallbackProvider,
        double delta)
    {
        if (provider is IIKSimulationAdvancable advancable && IsInstanceValid(provider))
        {
            advancable.AdvanceSimulation(delta);
            return;
        }

        if (fallbackProvider is IIKSimulationAdvancable fallbackAdvancable && IsInstanceValid(fallbackProvider))
        {
            fallbackAdvancable.AdvanceSimulation(delta);
        }
    }

    private void EnsureStageModifiers()
    {
        Skeleton3D skeleton = GetResolvedSkeleton();

        RemoveStageModifierFromPreviousSkeleton(_beginStageModifier, skeleton);
        RemoveStageModifierFromPreviousSkeleton(_footProviderStageModifier, skeleton);
        RemoveStageModifierFromPreviousSkeleton(_handAuthorityStageModifier, skeleton);
        RemoveStageModifierFromPreviousSkeleton(_endStageModifier, skeleton);
        _beginStageModifier = EnsureStageModifier(
            skeleton,
            _beginStageModifier,
            "CharacterIKBeginStage",
            isBeginStage: true);
        _footProviderStageModifier = EnsureFootProviderStageModifier(skeleton, _footProviderStageModifier);
        ForearmTwistModifier? forearmTwistModifier = skeleton.GetNodeOrNull<ForearmTwistModifier>("ForearmTwistModifier");
        _handAuthorityStageModifier = EnsureHandAuthorityStageModifier(skeleton, forearmTwistModifier);
        _endStageModifier = EnsureStageModifier(
            skeleton,
            _endStageModifier,
            "CharacterIKEndStage",
            isBeginStage: false);

        OrderStagePipeline(skeleton, forearmTwistModifier);
    }

    private static void RemoveStageModifierFromPreviousSkeleton(SkeletonModifier3D? modifier, Skeleton3D skeleton)
    {
        if (modifier is null
            || !IsInstanceValid(modifier)
            || modifier.GetParent() is not Skeleton3D previousSkeleton
            || ReferenceEquals(previousSkeleton, skeleton))
        {
            return;
        }

        RemoveOwnedStageModifier(modifier);
    }

    private static void RemoveOwnedStageModifier(SkeletonModifier3D? modifier)
    {
        if (modifier is null || !IsInstanceValid(modifier))
        {
            return;
        }

        modifier.Active = false;
        switch (modifier)
        {
            case StageModifier stage:
                stage.Callback = null;
                break;
            case FootProviderStageModifier footProviderStage:
                footProviderStage.CharacterIK = null;
                break;
            case HandAuthorityStageModifier handAuthorityStage:
                handAuthorityStage.CharacterIK = null;
                handAuthorityStage.ForearmTwistModifier = null;
                break;
            default:
                break;
        }

        modifier.GetParent()?.RemoveChild(modifier);
        if (!modifier.IsQueuedForDeletion())
        {
            modifier.QueueFree();
        }
    }

    private StageModifier EnsureStageModifier(
        Skeleton3D skeleton,
        StageModifier? stageModifier,
        StringName stageName,
        bool isBeginStage)
    {
        StageModifier modifier = stageModifier is not null && IsStageModifierAttachedToSkeleton(stageModifier, skeleton)
            ? stageModifier
            : new StageModifier
            {
                Name = stageName,
                Callback = isBeginStage ? OnBeginStage : OnEndStage,
            };
        modifier.Active = true;
        modifier.Influence = 1.0f;
        if (modifier.GetParent() is null)
        {
            skeleton.AddChild(modifier);
        }

        return modifier;
    }

    private HandAuthorityStageModifier? EnsureHandAuthorityStageModifier(
        Skeleton3D skeleton,
        ForearmTwistModifier? forearmTwistModifier)
    {
        if (forearmTwistModifier is null)
        {
            RemoveOwnedStageModifier(_handAuthorityStageModifier);
            return null;
        }

        HandAuthorityStageModifier modifier = IsStageModifierAttachedToSkeleton(_handAuthorityStageModifier, skeleton)
            ? _handAuthorityStageModifier!
            : new HandAuthorityStageModifier { Name = "CharacterIKHandAuthorityStage" };
        modifier.CharacterIK = this;
        modifier.ForearmTwistModifier = forearmTwistModifier;
        modifier.Active = true;
        modifier.Influence = 1.0f;
        if (modifier.GetParent() is null)
        {
            skeleton.AddChild(modifier);
        }

        return modifier;
    }

    private FootProviderStageModifier EnsureFootProviderStageModifier(
        Skeleton3D skeleton,
        FootProviderStageModifier? stageModifier)
    {
        FootProviderStageModifier modifier = stageModifier is not null && IsStageModifierAttachedToSkeleton(stageModifier, skeleton)
            ? stageModifier
            : new FootProviderStageModifier { Name = "CharacterIKFootProviderStage" };
        modifier.CharacterIK = this;
        modifier.Active = true;
        modifier.Influence = 1.0f;
        if (modifier.GetParent() is null)
        {
            skeleton.AddChild(modifier);
        }

        return modifier;
    }

    private static bool IsStageModifierAttachedToSkeleton(SkeletonModifier3D? modifier, Skeleton3D skeleton)
        => modifier is not null
           && IsInstanceValid(modifier)
           && !modifier.IsQueuedForDeletion()
           && ReferenceEquals(modifier.GetParent(), skeleton);

    private void OrderStagePipeline(
        Skeleton3D skeleton,
        ForearmTwistModifier? forearmTwistModifier)
    {
        // The ordering is inferred only from direct skeleton children, their configured foot targets,
        // and this CharacterIK instance's configured foot modifier groups. It intentionally has no
        // locomotion, contact, role, or scene-name policy.
        // Reuse collection storage and callbacks on retries. Lower-limb dependencies do not require adjacency:
        // packing the legs beside the provider would move them ahead of canonical hand copy and forearm twist.
        _footSyncStages.Clear();
        _hipReconciliationModifiers.Clear();
        _lowerLegConsumers.Clear();
        _footTargetSyncStage = null;
        int insertionIndex = skeleton.GetChildCount();
        int childCount = skeleton.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            Node child = skeleton.GetChild(i);
            // A base-pose presenter (native idle) stays ahead of the IK pipeline.
            if (child is SkeletonModifier3D and not IBasePoseModifier)
            {
                insertionIndex = Math.Min(insertionIndex, i);
            }

            if (child is FootTargetSyncController footSyncStage
                && IsFootTargetSyncStageForThisCharacter(footSyncStage))
            {
                _footSyncStages.Add(footSyncStage);
                _footTargetSyncStage ??= footSyncStage;
            }
            else if (child is HipReconciliationModifier hipReconciliationModifier)
            {
                _hipReconciliationModifiers.Add(hipReconciliationModifier);
            }
            else if (child is SkeletonModifier3D modifier && IsLowerLegConsumer(modifier))
            {
                _lowerLegConsumers.Add(modifier);
            }
        }

        foreach (FootTargetSyncController footSyncStage in _footSyncStages)
        {
            MoveChildToPipelineIndex(skeleton, footSyncStage, ref insertionIndex);
        }

        MoveChildToPipelineIndex(skeleton, _beginStageModifier!, ref insertionIndex);
        MoveChildToPipelineIndex(skeleton, _footProviderStageModifier!, ref insertionIndex);

        Node lastPrerequisite = _footProviderStageModifier!;
        foreach (HipReconciliationModifier hipReconciliationModifier in _hipReconciliationModifiers)
        {
            MoveChildAfterIfNeeded(skeleton, hipReconciliationModifier, lastPrerequisite);
            lastPrerequisite = hipReconciliationModifier;
        }

        if (forearmTwistModifier is not null)
        {
            // Keep the authored neck/arm/hand-copy sequence intact. Publish the unchanged atomic side samples
            // immediately before the retained forearm writer, and keep every participating leg downstream of it.
            MoveChildImmediatelyBefore(skeleton, _handAuthorityStageModifier!, forearmTwistModifier);
            if (forearmTwistModifier.GetIndex() > lastPrerequisite.GetIndex())
            {
                lastPrerequisite = forearmTwistModifier;
            }
        }

        foreach (SkeletonModifier3D lowerLegConsumer in _lowerLegConsumers)
        {
            MoveChildAfterIfNeeded(skeleton, lowerLegConsumer, lastPrerequisite);
            lastPrerequisite = lowerLegConsumer;
        }

        OpticalFingerTrackingModifier? opticalFingerModifier =
            skeleton.GetNodeOrNull<OpticalFingerTrackingModifier>("OpticalFingerTrackingModifier");
        if (opticalFingerModifier is not null)
        {
            int lastIndex = skeleton.GetChildCount() - 1;
            if (opticalFingerModifier.GetIndex() != lastIndex)
            {
                skeleton.MoveChild(opticalFingerModifier, lastIndex);
            }

            MoveChildImmediatelyBefore(skeleton, _endStageModifier!, opticalFingerModifier);
        }
        else if (_endStageModifier!.GetIndex() != skeleton.GetChildCount() - 1)
        {
            skeleton.MoveChild(_endStageModifier, skeleton.GetChildCount() - 1);
        }
    }

    private bool IsFootTargetSyncStageForThisCharacter(FootTargetSyncController footSyncStage)
        => IsFootTarget(footSyncStage.LeftFootTarget) || IsFootTarget(footSyncStage.RightFootTarget);

    private static void MoveChildToPipelineIndex(Skeleton3D skeleton, Node child, ref int insertionIndex)
    {
        if (child.GetIndex() != insertionIndex)
        {
            skeleton.MoveChild(child, insertionIndex);
        }

        insertionIndex++;
    }

    private static void MoveChildAfterIfNeeded(Skeleton3D skeleton, Node child, Node prerequisite)
    {
        if (child.GetIndex() < prerequisite.GetIndex())
        {
            // Removing an earlier child shifts the prerequisite left, so its old index is immediately after it.
            skeleton.MoveChild(child, prerequisite.GetIndex());
        }
    }

    private static void MoveChildImmediatelyBefore(Skeleton3D skeleton, Node child, Node successor)
    {
        int desiredIndex = successor.GetIndex() - (child.GetIndex() < successor.GetIndex() ? 1 : 0);
        if (child.GetIndex() != desiredIndex)
        {
            skeleton.MoveChild(child, desiredIndex);
        }
    }

    private bool IsLowerLegConsumer(SkeletonModifier3D modifier)
        => modifier is not (FootTargetSyncController or StageModifier or FootProviderStageModifier or HandAuthorityStageModifier)
           && ((modifier is LegIKController legIKController && IsFootTarget(legIKController.FootTarget))
               || IsModifierInFootGroup(modifier)
               || (modifier is TwoBoneIK3D && ReferencesFootTarget(modifier, "settings/0/target_node"))
               || (modifier is CopyTransformModifier3D && ReferencesFootTarget(modifier, "settings/0/reference_node")));

    private bool IsModifierInFootGroup(SkeletonModifier3D modifier)
        => IsInModifierGroup(modifier, RightFootModifierGroup) || IsInModifierGroup(modifier, LeftFootModifierGroup);

    private static bool IsInModifierGroup(SkeletonModifier3D modifier, SkeletonModifier3D[] modifierGroup)
    {
        foreach (SkeletonModifier3D groupModifier in modifierGroup)
        {
            if (ReferenceEquals(modifier, groupModifier))
            {
                return true;
            }
        }

        return false;
    }

    private bool ReferencesFootTarget(Node modifier, StringName propertyName)
    {
        NodePath targetPath = modifier.Get(propertyName).AsNodePath();
        return !targetPath.IsEmpty && IsFootTarget(modifier.GetNodeOrNull<Node3D>(targetPath));
    }

    private bool IsFootTarget(Node3D? target)
        => target is not null
           && (ReferenceEquals(target, ResolvedLeftFootIKTarget)
               || ReferenceEquals(target, ResolvedRightFootIKTarget));

    private void ApplyFootTargetProviders()
    {
        ApplyFootTargetProvider(
            RightFootTargetIntentProvider,
            RightFootFallbackIntentProvider,
            SelectValidTarget(ResolvedRightFootIKTarget, RightFootIKTarget),
            RightFootModifierGroup,
            _rightFootTargetActivityGate);
        ApplyFootTargetProvider(
            LeftFootTargetIntentProvider,
            LeftFootFallbackIntentProvider,
            SelectValidTarget(ResolvedLeftFootIKTarget, LeftFootIKTarget),
            LeftFootModifierGroup,
            _leftFootTargetActivityGate);
    }

    private static Node3D? SelectValidTarget(Node3D? resolvedTarget, Node3D? exportedTarget)
        => resolvedTarget is not null && IsInstanceValid(resolvedTarget) ? resolvedTarget : exportedTarget;

    private static void ApplyFootTargetProvider(
        IKTargetIntentProvider? provider,
        IKTargetIntentProvider? fallbackProvider,
        Node3D? target,
        SkeletonModifier3D[] modifierGroup,
        IKTargetActivityGate? targetActivityGate)
    {
        if (!TryGetValidTargetIntent(provider, out IKTargetIntentResolution resolution)
            && !TryGetValidTargetIntent(fallbackProvider, out resolution))
        {
            _ = ApplyFootModifierInfluence(
                new IKTargetIntent(target?.GlobalTransform ?? Transform3D.Identity, 0.0f),
                modifierGroup);
            targetActivityGate?.Apply(active: false);
            return;
        }

        IKTargetIntent intent = resolution.Intent;
        float influence = ApplyFootModifierInfluence(intent, modifierGroup);
        bool targetGate = influence > 0.0f;
        targetActivityGate?.Apply(targetGate);
        if (target is not null && targetGate && resolution.ShouldApplyTargetTransform)
        {
            SetWorldTransform(target, intent.WorldTransform);
        }
    }

    private static bool TryGetValidTargetIntent(
        IKTargetIntentProvider? provider,
        out IKTargetIntentResolution resolution)
    {
        if (provider is not null
            && IsInstanceValid(provider)
            && provider.TryGetTargetIntent(out resolution)
            && resolution.IsFinite)
        {
            return true;
        }

        resolution = default;
        return false;
    }

    private static void SetWorldTransform(Node3D node, Transform3D worldTransform)
    {
        Transform3D orthonormalWorldTransform = new(worldTransform.Basis.Orthonormalized(), worldTransform.Origin);
        node.GlobalTransform = orthonormalWorldTransform;
        node.Transform = node.GetParent() is Node3D parent
            ? parent.GlobalTransform.AffineInverse() * orthonormalWorldTransform
            : orthonormalWorldTransform;
        if (node.IsInsideTree())
        {
            node.ForceUpdateTransform();
        }
    }

    private static Transform3D GetWorldTransform(Node3D node)
        => node.GetParent() is Node3D parent ? parent.GlobalTransform * node.Transform : node.GlobalTransform;

    private static float ApplyFootModifierInfluence(IKTargetIntent intent, SkeletonModifier3D[] modifierGroup)
    {
        float influence = Mathf.Clamp(intent.DesiredInfluence, 0.0f, 1.0f);
        bool active = influence > 0.0f;

        foreach (SkeletonModifier3D modifier in modifierGroup)
        {
            if (modifier is FootTargetSyncController)
            {
                continue;
            }

            ApplyModifierInfluence(modifier, influence, active);
        }

        return influence;
    }

    private void EnsureDefaultModifierGroups(Skeleton3D skeleton)
    {
        if (HeadModifierGroup.Length == 0)
        {
            HeadModifierGroup = ResolveSkeletonModifierGroup(
                skeleton,
                "NeckSpineIK",
                "HeadCopyRotation",
                "NeckTwistDisperser");
        }

        if (RightHandModifierGroup.Length == 0)
        {
            RightHandModifierGroup = ResolveSkeletonModifierGroup(
                skeleton,
                "RightArmIKController",
                "RightArmTwoBoneIKController",
                "RightHandCopyRotation");
        }

        if (LeftHandModifierGroup.Length == 0)
        {
            LeftHandModifierGroup = ResolveSkeletonModifierGroup(
                skeleton,
                "LeftArmIKController",
                "LeftArmTwoBoneIKController",
                "LeftHandCopyRotation");
        }

        if (RightFootModifierGroup.Length == 0)
        {
            RightFootModifierGroup = ResolveSkeletonModifierGroup(
                skeleton,
                "RightLegIKController",
                "RightLegTwoBoneIKController",
                "CopyRightFootRotation");
        }

        if (LeftFootModifierGroup.Length == 0)
        {
            LeftFootModifierGroup = ResolveSkeletonModifierGroup(
                skeleton,
                "LeftLegIKController",
                "LeftLegTwoBoneIKController",
                "CopyLeftFootRotation");
        }
    }

    private static SkeletonModifier3D[] ResolveSkeletonModifierGroup(Skeleton3D skeleton, params string[] childNames)
    {
        List<SkeletonModifier3D> modifiers = [];
        foreach (string childName in childNames)
        {
            if (skeleton.GetNodeOrNull<SkeletonModifier3D>(childName) is SkeletonModifier3D modifier)
            {
                modifiers.Add(modifier);
            }
        }

        return [.. modifiers];
    }

    private void EnsureTargetActivityGates()
    {
        _headTargetActivityGate ??= new IKTargetActivityGate(ResolvedHeadIKTarget, ResolvedHeadIKSolveTarget);
        _rightHandTargetActivityGate ??= new IKTargetActivityGate(ResolvedRightHandIKTarget);
        _leftHandTargetActivityGate ??= new IKTargetActivityGate(ResolvedLeftHandIKTarget);
        _rightFootTargetActivityGate ??= new IKTargetActivityGate(ResolvedRightFootIKTarget);
        _leftFootTargetActivityGate ??= new IKTargetActivityGate(ResolvedLeftFootIKTarget);
    }

    private sealed class IKTargetActivityGate(Node3D? primary, Node3D? secondary = null)
    {
        private readonly TargetNodeState? _primaryState = primary is not null && IsInstanceValid(primary)
            ? new TargetNodeState(primary)
            : null;
        private readonly TargetNodeState? _secondaryState = secondary is not null && IsInstanceValid(secondary)
            ? new TargetNodeState(secondary)
            : null;
        private bool _active = true;

        public void Apply(bool active)
        {
            if (_active == active)
            {
                return;
            }

            _active = active;
            _primaryState?.Apply(active);
            _secondaryState?.Apply(active);
        }
    }

    private sealed class TargetNodeState(Node3D node)
    {
        private readonly Node3D _node = node;
        private readonly ProcessModeEnum _processMode = node.ProcessMode;
        private readonly uint? _collisionLayer = node is CollisionObject3D collisionObject ? collisionObject.CollisionLayer : null;
        private readonly uint? _collisionMask = node is CollisionObject3D collisionObject ? collisionObject.CollisionMask : null;
        private readonly List<CollisionShapeState> _collisionShapeStates = BuildCollisionShapeStates(node);

        public void Apply(bool active)
        {
            if (!IsInstanceValid(_node))
            {
                return;
            }

            _node.ProcessMode = active ? _processMode : ProcessModeEnum.Disabled;
            if (_node is CollisionObject3D collisionObject && _collisionLayer.HasValue && _collisionMask.HasValue)
            {
                collisionObject.CollisionLayer = active ? _collisionLayer.Value : 0u;
                collisionObject.CollisionMask = active ? _collisionMask.Value : 0u;
            }

            foreach (CollisionShapeState collisionShapeState in _collisionShapeStates)
            {
                collisionShapeState.Apply(active);
            }
        }

        private static List<CollisionShapeState> BuildCollisionShapeStates(Node node)
        {
            List<CollisionShapeState> states = [];
            AddCollisionShapeStates(node, states);
            return states;
        }

        private static void AddCollisionShapeStates(Node node, List<CollisionShapeState> states)
        {
            int childCount = node.GetChildCount();
            for (int i = 0; i < childCount; i++)
            {
                Node child = node.GetChild(i);
                if (child is CollisionShape3D collisionShape)
                {
                    states.Add(new CollisionShapeState(collisionShape));
                }

                AddCollisionShapeStates(child, states);
            }
        }
    }

    private sealed class CollisionShapeState(CollisionShape3D collisionShape)
    {
        private readonly CollisionShape3D _collisionShape = collisionShape;
        private readonly bool _disabled = collisionShape.Disabled;

        public void Apply(bool active)
        {
            if (!IsInstanceValid(_collisionShape))
            {
                return;
            }

            _collisionShape.SetDeferred(CollisionShape3D.PropertyName.Disabled, !active || _disabled);
        }
    }

    private void EnsureActuators()
    {
        if (_headActuator is not null && _rightHandActuator is not null && _leftHandActuator is not null)
        {
            return;
        }

        CharacterBody3D headTarget = ResolvedHeadIKTarget
                                     ?? throw new InvalidOperationException(
                                          $"{GetType().Name} head target not resolved before actuator setup.");
        AnimatableBody3D rightHandTarget = ResolvedRightHandIKTarget
                                           ?? throw new InvalidOperationException(
                                                $"{GetType().Name} right-hand target not resolved before actuator setup.");
        AnimatableBody3D leftHandTarget = ResolvedLeftHandIKTarget
                                          ?? throw new InvalidOperationException(
                                               $"{GetType().Name} left-hand target not resolved before actuator setup.");

        _headActuator = new IKTargetBodyActuator(headTarget)
        {
            MaximumSpeed = HeadTargetMaximumSpeed,
            SnapDistance = float.MaxValue,
        };

        _headTargetPipeline = new IKTargetPipeline(BuildHeadTargetFollowState, [], _headActuator);

        _rightHandActuator = new IKTargetAnimatableActuator(
            rightHandTarget,
            ResolveRightHandProfileShapes())
        {
            MaximumSpeed = HandTargetMaximumSpeed,
            PositionResponsiveness = HandTargetPositionResponsiveness,
            MaximumAcceleration = HandTargetMaximumAcceleration,
            SnapDistance = HandTargetSettleDistance,
            RotationResponsiveness = HandTargetRotationResponsiveness,
            PhysicalInteractionCollisionMask = HandPhysicalInteractionCollisionMask,
            ImpactApproachSpeedThreshold = HandImpactApproachSpeedThreshold,
            ImpactImpulsePerSpeed = HandImpactImpulsePerSpeed,
            ImpactImpulseCap = HandImpactImpulseCap,
            SustainedPushSpeedThreshold = HandSustainedPushSpeedThreshold,
            SustainedForcePerSpeed = HandSustainedForcePerSpeed,
            SustainedForceCap = HandSustainedForceCap,
        };

        _rightHandTargetPipeline = new IKTargetPipeline(
            BuildRightHandTargetFollowState,
            () => RightHandIKTargetContributors,
            _rightHandActuator);

        _leftHandActuator = new IKTargetAnimatableActuator(
            leftHandTarget,
            ResolveLeftHandProfileShapes())
        {
            MaximumSpeed = HandTargetMaximumSpeed,
            PositionResponsiveness = HandTargetPositionResponsiveness,
            MaximumAcceleration = HandTargetMaximumAcceleration,
            SnapDistance = HandTargetSettleDistance,
            RotationResponsiveness = HandTargetRotationResponsiveness,
            PhysicalInteractionCollisionMask = HandPhysicalInteractionCollisionMask,
            ImpactApproachSpeedThreshold = HandImpactApproachSpeedThreshold,
            ImpactImpulsePerSpeed = HandImpactImpulsePerSpeed,
            ImpactImpulseCap = HandImpactImpulseCap,
            SustainedPushSpeedThreshold = HandSustainedPushSpeedThreshold,
            SustainedForcePerSpeed = HandSustainedForcePerSpeed,
            SustainedForceCap = HandSustainedForceCap,
        };

        _leftHandTargetPipeline = new IKTargetPipeline(
            BuildLeftHandTargetFollowState,
            () => LeftHandIKTargetContributors,
            _leftHandActuator);
    }

    /// <summary>
    /// Returns profile-backed query shapes for the right hand actuator.
    /// </summary>
    protected virtual IReadOnlyList<HandProfileShape> ResolveRightHandProfileShapes()
        => [];

    /// <summary>
    /// Returns profile-backed query shapes for the left hand actuator.
    /// </summary>
    protected virtual IReadOnlyList<HandProfileShape> ResolveLeftHandProfileShapes()
        => [];

    private sealed partial class StageModifier : SkeletonModifier3D
    {
        public Action<double>? Callback
        {
            get; set;
        }

        public override void _ProcessModificationWithDelta(double delta)
            => Callback?.Invoke(delta);
    }

    private sealed partial class FootProviderStageModifier : SkeletonModifier3D
    {
        public CharacterIK? CharacterIK
        {
            get;
            set;
        }

        public override void _ProcessModificationWithDelta(double delta)
            => CharacterIK?.OnFootProviderStage(delta);
    }

    /// <summary>Publishes canonical hand authority after hand copy and immediately before forearm twist.</summary>
    private sealed partial class HandAuthorityStageModifier : SkeletonModifier3D
    {
        public CharacterIK? CharacterIK
        {
            get;
            set;
        }

        public ForearmTwistModifier? ForearmTwistModifier
        {
            get;
            set;
        }

        public override void _ProcessModificationWithDelta(double delta)
        {
            _ = delta;
            if (CharacterIK is not { } characterIK || ForearmTwistModifier is not { } forearmTwistModifier)
            {
                return;
            }

            Skeleton3D? skeleton = GetSkeleton();
            if (skeleton is null || !IsInstanceValid(skeleton))
            {
                return;
            }

            ulong token = ForearmTwistModificationPass.Begin(skeleton);
            SubmitSide(characterIK, forearmTwistModifier, skeleton, LimbSide.Left, token);
            SubmitSide(characterIK, forearmTwistModifier, skeleton, LimbSide.Right, token);
        }

        private static void SubmitSide(
            CharacterIK characterIK,
            ForearmTwistModifier modifier,
            Skeleton3D skeleton,
            LimbSide side,
            ulong token)
        {
            int handBoneIndex = skeleton.FindBone(side == LimbSide.Left ? "LeftHand" : "RightHand");
            if (handBoneIndex < 0)
            {
                modifier.SubmitAuthoritySample(side, ForearmTwistAuthoritySample.Unready(token));
                return;
            }

            Transform3D canonicalHandTransform = skeleton.GetBoneGlobalPose(handBoneIndex);
            HandAuthorityState authority = side == LimbSide.Left ? characterIK._leftHandAuthority : characterIK._rightHandAuthority;
            modifier.SubmitAuthoritySample(
                side,
                new ForearmTwistAuthoritySample(
                    canonicalHandTransform,
                    authority.Influence,
                    ForearmTwistAuthoritySample.IsFinite(canonicalHandTransform),
                    authority.Kind,
                    authority.SourceIdentity,
                    authority.Epoch,
                    token));
        }
    }

    private readonly record struct HandAuthorityState(
        ForearmTwistAuthorityKind Kind,
        ulong SourceIdentity,
        ulong Epoch,
        float Influence)
    {
        public static HandAuthorityState Animation(LimbSide side)
            => new(
                ForearmTwistAuthorityKind.Animation,
                side == LimbSide.Left ? 1UL : 2UL,
                0,
                0.0f);

        public HandAuthorityState(ForearmTwistAuthorityKind kind, ulong sourceIdentity, ulong epoch)
            : this(kind, sourceIdentity, epoch, 1.0f)
        {
        }
    }

    /// <summary>
    /// Resolves a target intent using explicit provider, fallback provider, and finally a safe transform.
    /// </summary>
    protected static IKTargetIntent ResolveTargetIntent(
        IKTargetIntentProvider? provider,
        IKTargetIntentProvider? fallbackProvider,
        Transform3D safeFallbackTransform)
    {
        return ResolveValidTargetIntentProvider(provider, fallbackProvider)?.GetTargetIntent()
            ?? new IKTargetIntent(safeFallbackTransform, 0.0f);
    }

    private static IKTargetIntentProvider? ResolveValidTargetIntentProvider(
        IKTargetIntentProvider? provider, IKTargetIntentProvider? fallbackProvider)
        => provider is not null && IsInstanceValid(provider) ? provider
            : fallbackProvider is not null && IsInstanceValid(fallbackProvider) ? fallbackProvider : null;

    /// <summary>
    /// Applies provider influence to all direct and side-effect modifiers for a limb.
    /// </summary>
    protected static float ApplyModifierInfluence(IKTargetIntent intent, params SkeletonModifier3D?[] modifiers)
    {
        float influence = Mathf.Clamp(intent.DesiredInfluence, 0.0f, 1.0f);
        bool active = influence > 0.0f;

        foreach (SkeletonModifier3D? modifier in modifiers)
        {
            ApplyModifierInfluence(modifier, influence, active);
        }

        return influence;
    }

    /// <summary>
    /// Applies provider influence to all direct and side-effect modifiers for a limb.
    /// </summary>
    protected static float ApplyModifierInfluence(IKTargetIntent intent, SkeletonModifier3D? primaryModifier, SkeletonModifier3D[] modifierGroup)
    {
        float influence = Mathf.Clamp(intent.DesiredInfluence, 0.0f, 1.0f);
        bool active = influence > 0.0f;

        ApplyModifierInfluence(primaryModifier, influence, active);
        foreach (SkeletonModifier3D modifier in modifierGroup)
        {
            ApplyModifierInfluence(modifier, influence, active);
        }

        return influence;
    }

    private static void ApplyModifierInfluence(SkeletonModifier3D? modifier, float influence, bool active)
    {
        if (modifier is null || !IsInstanceValid(modifier))
        {
            return;
        }

        modifier.Influence = influence;
        modifier.Active = active;
    }
}
