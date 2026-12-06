using System.Collections.ObjectModel;
using AlleyCat.Sense;
using Godot;
using Godot.Collections;

namespace AlleyCat.Vision;

/// <summary>
/// Godot node facade exposing eye look and blink control to scene consumers.
/// </summary>
[GlobalClass]
public partial class EyesBehaviour : Node, IVision, IVisibleCueSurveySource
{
    private const float DefaultSaccadeIntervalSeconds = 1f;
    private const float DefaultSaccadeSpeedMetresPerSecond = 0.6f;
    private const float DefaultSaccadeAmplitudeMetres = 0.075f;
    private const double MinimumVisualSurveyIntervalSeconds = 0.05d;
    private const uint VisionOccluderLayer = 1u << 4;
    private static readonly StringName _visualSubjectsGroupName = new("VisualSubjects");
    private static readonly IReadOnlyList<Type> _perceptTypes =
        new ReadOnlyCollection<Type>([typeof(VisualSurveyPercept), typeof(LookTargetChangedPercept)]);

    private EyesController? _controller;
    private EyesTransformGaze? _transformGaze;
    private VisualCue? _lookTarget;
    private bool _lookTargetExplicitlyAssigned;
    private bool _deferredRefreshScheduled;
    private bool _lateGazeCompositionScheduled;
    private double _lateGazeDeltaSeconds;
    private long _bindingGeneration;
    private readonly RandomNumberGenerator _saccadeRandom = new();
    private Vector3 _saccadeAnchorGlobalPosition = new(0f, 0f, -1f);
    private Vector3 _currentSaccadeOffsetGlobal;
    private Vector3 _targetSaccadeOffsetGlobal;
    private float _timeUntilSaccadeAnchorPoll;
    private bool _hasSaccadeAnchor;
    private readonly Array<Rid> _selfCollisionExclusions = [];
    private double _secondsUntilVisualSurvey;
    private readonly VisionImageCapture _imageCapture = new();
    private Func<Camera3D?>? _runtimeVisionCameraResolver;

    /// <inheritdoc />
    public event Action<IPercept>? Perceived;

    /// <inheritdoc />
    public IReadOnlyList<Type> PerceptTypes => _perceptTypes;

    /// <summary>
    /// Gets or sets the animation tree controlled by this behaviour.
    /// </summary>
    [ExportGroup("Targets")]
    [Export]
    public AnimationTree? AnimationTree
    {
        get;
        set
        {
            AnimationTree? previousTree = field;
            field = value;
            if (_controller is not null && !AreSameNode(previousTree, value))
            {
                DeactivateController();
            }

            TryInitialiseController();
            ScheduleDeferredRefresh();
        }
    }

    /// <summary>
    /// Gets or sets the viewpoint or head marker used as the eye origin.
    /// </summary>
    [Export]
    public Node3D? EyeOrigin
    {
        get;
        set
        {
            if (!AreSameNode(field, value))
            {
                InvalidatePendingGazeWork();
                InvalidatePendingCaptures();
            }

            field = value;
            ScheduleDeferredRefresh();
        }
    }

    /// <summary>
    /// Gets or sets the template-authored vision camera the NPC vision rig exposes for image
    /// capture. The player role instead resolves its camera to the active XR runtime camera at the
    /// player-role composition boundary outside this namespace.
    /// </summary>
    [Export]
    public Camera3D? VisionCamera
    {
        get;
        set
        {
            if (!AreSameNode(field, value))
            {
                InvalidatePendingCaptures();
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the left eye node rotated by the transform-driven gaze backend. Assigning both
    /// eye nodes selects that backend; neither keeps the default blendshape backend.
    /// </summary>
    [Export]
    public Node3D? LeftEye
    {
        get;
        set
        {
            Node3D? previousEye = field;
            field = value;
            if (_controller is not null && !AreSameNode(previousEye, value))
            {
                DeactivateController();
            }

            ScheduleDeferredRefresh();
        }
    }

    /// <summary>
    /// Gets or sets the right eye node rotated by the transform-driven gaze backend. Assigning both
    /// eye nodes selects that backend; neither keeps the default blendshape backend.
    /// </summary>
    [Export]
    public Node3D? RightEye
    {
        get;
        set
        {
            Node3D? previousEye = field;
            field = value;
            if (_controller is not null && !AreSameNode(previousEye, value))
            {
                DeactivateController();
            }

            ScheduleDeferredRefresh();
        }
    }

    /// <inheritdoc />
    [Export]
    public VisualCue? LookTarget
    {
        get => _lookTarget;
        set => SetLookTarget(value);
    }

    /// <summary>
    /// Gets or sets how often the gaze anchor is re-polled for saccades, in seconds.
    /// </summary>
    [ExportGroup("Saccades")]
    [Export(PropertyHint.Range, "0,10,0.05,or_greater")]
    public float SaccadeInterval
    {
        get;
        set => field = Mathf.Max(0f, value);
    } = DefaultSaccadeIntervalSeconds;

    /// <summary>
    /// Gets or sets how quickly the active saccade offset moves towards a new offset, in metres per second.
    /// </summary>
    [Export(PropertyHint.Range, "0,1,0.005,or_greater")]
    public float SaccadeSpeed
    {
        get;
        set => field = Mathf.Max(0f, value);
    } = DefaultSaccadeSpeedMetresPerSecond;

    /// <summary>
    /// Gets or sets the maximum saccade offset amplitude around the gaze anchor, in metres.
    /// </summary>
    [Export(PropertyHint.Range, "0,0.25,0.001,or_greater")]
    public float SaccadeAmplitude
    {
        get;
        set
        {
            field = Mathf.Max(0f, value);
            if (Mathf.IsZeroApprox(field))
            {
                _currentSaccadeOffsetGlobal = Vector3.Zero;
                _targetSaccadeOffsetGlobal = Vector3.Zero;
            }
        }
    } = DefaultSaccadeAmplitudeMetres;

    /// <summary>
    /// Gets or sets the maximum horizontal eye angle in degrees.
    /// </summary>
    [ExportGroup("Look")]
    [Export(PropertyHint.Range, "1,90,0.5")]
    public float MaxHorizontalAngleDegrees
    {
        get => _controller?.MaxHorizontalAngleDegrees ?? _maxHorizontalAngleDegrees;
        set
        {
            _maxHorizontalAngleDegrees = Mathf.Max(0.1f, value);
            if (_controller is EyesController controller)
            {
                controller.MaxHorizontalAngleDegrees = _maxHorizontalAngleDegrees;
            }
        }
    }

    /// <summary>
    /// Gets or sets the maximum vertical eye angle in degrees.
    /// </summary>
    [Export(PropertyHint.Range, "1,90,0.5")]
    public float MaxVerticalAngleDegrees
    {
        get => _controller?.MaxVerticalAngleDegrees ?? _maxVerticalAngleDegrees;
        set
        {
            _maxVerticalAngleDegrees = Mathf.Max(0.1f, value);
            if (_controller is EyesController controller)
            {
                controller.MaxVerticalAngleDegrees = _maxVerticalAngleDegrees;
            }
        }
    }

    /// <summary>
    /// Gets or sets the smoothing time in seconds used for visible eye movement.
    /// </summary>
    [Export(PropertyHint.Range, "0,1,0.01,or_greater")]
    public float LookSmoothingTime
    {
        get => _controller?.LookSmoothingTime ?? _lookSmoothingTime;
        set
        {
            _lookSmoothingTime = Mathf.Max(0f, value);
            if (_controller is EyesController controller)
            {
                controller.LookSmoothingTime = _lookSmoothingTime;
            }

            ScheduleDeferredRefresh();
        }
    }

    /// <summary>
    /// Gets or sets the minimum random interval between blinks.
    /// </summary>
    [ExportGroup("Blink")]
    [Export(PropertyHint.Range, "0,30,0.1,or_greater")]
    public float MinimumBlinkInterval
    {
        get => _controller?.MinimumBlinkInterval ?? _minimumBlinkInterval;
        set
        {
            _minimumBlinkInterval = Mathf.Max(0f, value);
            if (_controller is EyesController controller)
            {
                controller.MinimumBlinkInterval = _minimumBlinkInterval;
            }
        }
    }

    /// <summary>
    /// Gets or sets the maximum random interval between blinks.
    /// </summary>
    [Export(PropertyHint.Range, "0,30,0.1,or_greater")]
    public float MaximumBlinkInterval
    {
        get => _controller?.MaximumBlinkInterval ?? _maximumBlinkInterval;
        set
        {
            _maximumBlinkInterval = Mathf.Max(0f, value);
            if (_controller is EyesController controller)
            {
                controller.MaximumBlinkInterval = _maximumBlinkInterval;
            }
        }
    }

    /// <summary>
    /// Gets or sets the duration of a blink in seconds.
    /// </summary>
    [Export(PropertyHint.Range, "0.01,2,0.01,or_greater")]
    public float BlinkDuration
    {
        get => _controller?.BlinkDuration ?? _blinkDuration;
        set
        {
            _blinkDuration = Mathf.Max(0.01f, value);
            if (_controller is EyesController controller)
            {
                controller.BlinkDuration = _blinkDuration;
            }
        }
    }

    private float _maxHorizontalAngleDegrees = 35f;
    private float _maxVerticalAngleDegrees = 25f;
    private float _lookSmoothingTime = 0.08f;
    private float _minimumBlinkInterval = 2.5f;
    private float _maximumBlinkInterval = 6f;
    private float _blinkDuration = 0.3f;

    /// <summary>Gets or sets the horizontal visual sensing half-angle in degrees.</summary>
    [ExportGroup("Visual Scanning")]
    [Export(PropertyHint.Range, "1,180,0.5")]
    public float HorizontalSensingHalfAngleDegrees { get; set; } = 60f;

    /// <summary>Gets or sets the vertical visual sensing half-angle in degrees.</summary>
    [Export(PropertyHint.Range, "1,90,0.5")]
    public float VerticalSensingHalfAngleDegrees { get; set; } = 45f;

    /// <summary>Gets or sets the physics mask used to test VisionOccluder geometry.</summary>
    [Export(PropertyHint.Layers3DPhysics)]
    public uint VisionOcclusionMask
    {
        get;
        set => field = value == VisionOccluderLayer
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"{nameof(VisionOcclusionMask)} must contain only the VisionOccluder physics layer.");
    } = VisionOccluderLayer;

    /// <summary>Gets or sets the tolerated distance from a cue sample endpoint in metres.</summary>
    [Export(PropertyHint.Range, "0,1,0.001,or_greater")]
    public float VisionEndpointTolerance { get; set; } = 0.025f;

    /// <summary>Gets or sets the interval between visual surveys.</summary>
    [Export(PropertyHint.Range, "0.05,30,0.05,or_greater")]
    public double VisualSurveyIntervalSeconds
    {
        get;
        set
        {
            ValidateVisualSurveyInterval(value);
            field = value;
        }
    } = 1d;

    /// <inheritdoc />
    public Camera3D? Camera
    {
        get
        {
            if (_runtimeVisionCameraResolver is { } resolver)
            {
                // The runtime resolver (the player-role composition boundary) is authoritative once
                // installed: while the XR camera is unavailable the vision camera reads null so
                // capture fails clearly instead of silently falling back to the inherited rig.
                Camera3D? resolved = resolver();
                return IsLiveVisionCamera(resolved) ? resolved : null;
            }

            return IsLiveVisionCamera(VisionCamera) ? VisionCamera : null;
        }
    }

    /// <summary>
    /// Installs, replaces, or clears the runtime vision-camera resolver. Resolvers must return the
    /// currently configured camera or <c>null</c> when unavailable and must not throw; a
    /// <c>null</c> return makes <see cref="Camera"/> read <c>null</c> until a camera becomes
    /// available. Installing or replacing a resolver invalidates in-flight captures.
    /// </summary>
    /// <param name="resolver">The resolver delegate, or <c>null</c> to clear it.</param>
    public void SetRuntimeVisionCameraResolver(Func<Camera3D?>? resolver)
    {
        _runtimeVisionCameraResolver = resolver;
        InvalidatePendingCaptures();
    }

    private static bool IsLiveVisionCamera(Camera3D? camera)
        => camera is not null && IsInstanceValid(camera) && !camera.IsQueuedForDeletion();

    /// <inheritdoc />
    public async ValueTask<Image> CaptureImage()
    {
        Camera3D camera = Camera
            ?? throw new InvalidOperationException(
                $"{nameof(EyesBehaviour)} '{DescribeNodePath()}' cannot capture an image without a configured vision "
                + $"camera: {nameof(Camera)} is null. The player resolves the XR runtime camera once initialised; "
                + $"NPCs require the template-authored vision rig camera.");

        // Only the template-authored rig camera is re-synced from the eye origin; the runtime-resolved
        // player camera is owned by the XR runtime and must never be moved by the capture path.
        return await _imageCapture.CaptureAsync(
            camera,
            EyeOrigin,
            resyncCameraFromEyeOrigin: AreSameNode(camera, VisionCamera));
    }

    private void InvalidatePendingCaptures() => _imageCapture.Invalidate();

    /// <inheritdoc />
    public override void _EnterTree()
    {
        ValidateVisualSurveyInterval(VisualSurveyIntervalSeconds);
        _secondsUntilVisualSurvey = VisualSurveyIntervalSeconds;
        SetProcess(true);
        SetPhysicsProcess(true);
    }

    /// <inheritdoc />
    public override void _ExitTree()
    {
        InvalidatePendingGazeWork();
        InvalidatePendingCaptures();
    }

    /// <inheritdoc />
    public override void _Ready()
    {
        ValidateVisualSurveyInterval(VisualSurveyIntervalSeconds);
        _saccadeRandom.Randomize();
        AnimationTree ??= GetParentOrNull<AnimationTree>();
        EyeOrigin ??= GetParentOrNull<Node3D>();
        TryInitialiseController();
        if (_controller is null)
        {
            return;
        }

        SetProcess(true);
        SetPhysicsProcess(true);
    }

    private void TryInitialiseController()
    {
        bool usesTransformGaze = false;
        if (IsInsideTree())
        {
            if (!IsValidNode(AnimationTree))
            {
                AnimationTree? resolvedAnimationTree = GetNodeOrNull<AnimationTree>("../AnimationTree");
                if (resolvedAnimationTree is not null)
                {
                    AnimationTree = resolvedAnimationTree;
                }
            }

            if (!IsValidNode(EyeOrigin))
            {
                EyeOrigin = ResolveConventionEyeOrigin();
            }

            VisualCue? conventionLookTarget = ResolveConventionLookTarget();
            if (!_lookTargetExplicitlyAssigned && conventionLookTarget is not null && !AreSameNode(_lookTarget, conventionLookTarget))
            {
                SetResolvedLookTarget(conventionLookTarget, explicitlyAssigned: false);
            }
            else if (!IsValidNode(_lookTarget))
            {
                SetResolvedLookTarget(null, explicitlyAssigned: false);
            }

            // The active gaze backend is inferred from eye-node authoring, never selected explicitly.
            ValidateEyeNodePairAuthoring();
            usesTransformGaze = IsValidNode(LeftEye) && IsValidNode(RightEye);
            if (_controller is not null && _controller.TransformGazeOutput != usesTransformGaze)
            {
                // Gaze output ownership is exclusive: rebuild the controller when authoring selects
                // a different backend, restoring any transform-controlled eyes to their neutral pose.
                DeactivateController();
            }
        }

        AnimationTree? animationTree = AnimationTree;
        if (_controller is not null || animationTree is null || !IsInstanceValid(animationTree))
        {
            return;
        }

        _controller = new EyesController(animationTree, usesTransformGaze)
        {
            MaxHorizontalAngleDegrees = _maxHorizontalAngleDegrees,
            MaxVerticalAngleDegrees = _maxVerticalAngleDegrees,
            LookSmoothingTime = _lookSmoothingTime,
            MinimumBlinkInterval = _minimumBlinkInterval,
            MaximumBlinkInterval = _maximumBlinkInterval,
            BlinkDuration = _blinkDuration,
        };
        _transformGaze = usesTransformGaze ? new EyesTransformGaze(LeftEye!, RightEye!) : null;
        SetProcess(true);
    }

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        if (_transformGaze is not null)
        {
            // Transform backend: the gaze composition reads and writes against the solved head
            // pose, which the skeleton modifiers solve after every regular process callback. The
            // composition is therefore deferred to the end-of-frame late pass — after the solve,
            // before presentation — so the eyes consume the same-frame solved head pose the
            // renderer presents instead of a one-frame-stale one. Blink keeps
            // its process-pass cadence in both backends.
            EnsureActiveController();
            if (_controller is null)
            {
                return;
            }

            _controller.UpdateBlink(delta);
            ScheduleLateGazeComposition(delta);
            return;
        }

        ProcessLookAndBlink(delta);
    }

    /// <inheritdoc />
    public override void _PhysicsProcess(double delta) => ProcessVisualSurvey(delta);

    private void ProcessLookAndBlink(double delta)
    {
        EnsureActiveController();
        if (_controller is not EyesController controller)
        {
            return;
        }

        PublishEyeOriginToController(controller);
        Vector3 lookPoint = UpdateSaccadeLookPoint(delta);
        controller.Update(delta, lookPoint);
    }

    private void EnsureActiveController()
    {
        if (_controller is not null && !IsInstanceValid(_controller.AnimationTree))
        {
            DeactivateController();
            AnimationTree = IsInsideTree() ? GetNodeOrNull<AnimationTree>("../AnimationTree") : null;
        }

        TryInitialiseController();
    }

    private void PublishEyeOriginToController(EyesController controller)
    {
        if (EyeOrigin is not Node3D eyeOrigin)
        {
            return;
        }

        controller.EyeOriginGlobalTransform = IsValidNode(eyeOrigin) && eyeOrigin.IsInsideTree()
            ? eyeOrigin.GlobalTransform
            : Transform3D.Identity;
    }

    private void ScheduleLateGazeComposition(double deltaSeconds)
    {
        _lateGazeDeltaSeconds = deltaSeconds;
        if (_lateGazeCompositionScheduled)
        {
            return;
        }

        _lateGazeCompositionScheduled = true;
        _ = CallDeferred(MethodName.RunScheduledLateGazeComposition, _bindingGeneration);
    }

    /// <summary>
    /// Deferred entry point of the per-frame transform-backend gaze composition; runs after the
    /// frame's skeleton-modifier solve.
    /// </summary>
    private void RunScheduledLateGazeComposition(long bindingGeneration)
    {
        // An obsolete callback must not consume or cancel a new binding's pending work.
        if (bindingGeneration != _bindingGeneration || !_lateGazeCompositionScheduled)
        {
            return;
        }

        _lateGazeCompositionScheduled = false;
        ApplyLateGazeComposition(_lateGazeDeltaSeconds);
    }

    /// <summary>
    /// Composes the transform-backend gaze against the current solved head pose: resolves the
    /// eye-origin transform, advances the saccade and smoothing state by the supplied delta, and
    /// writes both eye-node transforms. Called in the post-skeleton-solve late pass so every read
    /// and write uses the same-frame solved head pose the renderer presents.
    /// </summary>
    private void ApplyLateGazeComposition(double deltaSeconds)
    {
        if (!IsInsideTree() || IsQueuedForDeletion()
            || _controller is not EyesController controller || _transformGaze is not EyesTransformGaze transformGaze
            || !IsLiveGazeNode(controller.AnimationTree)
            || !IsLiveGazeNode(EyeOrigin) || !IsLiveGazeNode(LeftEye) || !IsLiveGazeNode(RightEye)
            || !EyeOrigin!.IsInsideTree() || !LeftEye!.IsInsideTree() || !RightEye!.IsInsideTree())
        {
            return;
        }

        PublishEyeOriginToController(controller);
        Vector3 lookPoint = UpdateSaccadeLookPoint(deltaSeconds);
        controller.UpdateLook(deltaSeconds, lookPoint);
        transformGaze.ApplyGaze(controller.EyeOriginGlobalTransform, controller.ResolveCurrentGazeDelta());
    }

    private static bool IsLiveGazeNode(Node? node) => IsValidNode(node) && !node!.IsQueuedForDeletion();

    private void InvalidatePendingGazeWork()
    {
        _bindingGeneration++;
        _lateGazeCompositionScheduled = false;
        _deferredRefreshScheduled = false;
        _lateGazeDeltaSeconds = 0d;
    }

    /// <summary>
    /// Resolves the current gaze anchor in world space before presentation saccade offsets are applied.
    /// </summary>
    protected virtual Vector3 ResolveWorldLookPoint()
    {
        if (ResolveLiveLookTargetNode() is { } lookTarget)
        {
            return lookTarget.GlobalPosition;
        }

        Transform3D eyeOriginTransform = ResolveEyeOriginGlobalTransform();
        return eyeOriginTransform.Origin - eyeOriginTransform.Basis.Z.Normalized();
    }

    /// <inheritdoc />
    private IReadOnlyList<VisualScanResult> AcquireVisualScan()
    {
        if (!IsInsideTree())
        {
            return [];
        }

        Transform3D eyeTransform = ResolveEyeOriginGlobalTransform();
        IVisualSubject? selfSubject = FindNearestVisualSubject();
        PopulateSelfCollisionExclusions(selfSubject);
        List<VisualScanResult> results = [];

        foreach (Node node in GetTree().GetNodesInGroup(_visualSubjectsGroupName))
        {
            if (node is not IVisualSubject subject)
            {
                throw new InvalidOperationException(
                    $"Visual scan requires every '{_visualSubjectsGroupName}' group member to implement {nameof(IVisualSubject)}, but node '{node.GetPath()}' does not.");
            }

            if (ReferenceEquals(subject, selfSubject))
            {
                continue;
            }

            List<VisualCue> visibleCues = [];
            foreach (VisualCue cue in subject.VisualCues)
            {
                if (cue.Prominence <= 0f || !float.IsFinite(cue.Prominence))
                {
                    continue;
                }

                if (IsCueVisible(eyeTransform, cue))
                {
                    visibleCues.Add(cue);
                }
            }

            if (visibleCues.Count > 0)
            {
                results.Add(new VisualScanResult(subject, visibleCues));
            }
        }

        return System.Array.AsReadOnly(results.ToArray());
    }

    private void ProcessVisualSurvey(double delta)
    {
        ValidateVisualSurveyInterval(VisualSurveyIntervalSeconds);
        _secondsUntilVisualSurvey -= Math.Max(delta, 0d);
        if (_secondsUntilVisualSurvey > 0d)
        {
            return;
        }

        _secondsUntilVisualSurvey = VisualSurveyIntervalSeconds;
        IReadOnlyList<VisualScanResult> results = AcquireVisualScan();
        Volatile.Write(ref _lastVisibleCueSurvey, results);
        string[] subjectFullIDs = new string[results.Count];
        for (int index = 0; index < results.Count; index++)
        {
            subjectFullIDs[index] = results[index].Subject.FullId;
        }

        Perceived?.Invoke(new VisualSurveyPercept(subjectFullIDs));
    }

    /// <summary>The most recent survey's per-cue visibility snapshot, published for read-only consumers.</summary>
    private IReadOnlyList<VisualScanResult>? _lastVisibleCueSurvey;

    /// <inheritdoc cref="IVisibleCueSurveySource.LastVisibleCueSurvey" />
    IReadOnlyList<VisualScanResult>? IVisibleCueSurveySource.LastVisibleCueSurvey => Volatile.Read(ref _lastVisibleCueSurvey);

    private static void ValidateVisualSurveyInterval(double value)
    {
        if (!double.IsFinite(value) || value < MinimumVisualSurveyIntervalSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(VisualSurveyIntervalSeconds),
                value,
                $"Visual survey interval must be finite and at least {MinimumVisualSurveyIntervalSeconds} seconds.");
        }
    }

    private bool IsCueVisible(Transform3D eyeTransform, VisualCue cue)
    {
        foreach (Vector3 localSample in cue.GetSampleLocalPositions())
        {
            if (IsSampleVisible(eyeTransform, cue.GlobalTransform * localSample, cue.MaxVisibleDistance))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsSampleVisible(Transform3D eyeTransform, Vector3 sample, float maximumDistance)
    {
        Node3D eyeOrigin = ResolveEyeOriginNode();
        PhysicsDirectSpaceState3D directSpaceState = eyeOrigin.GetWorld3D().DirectSpaceState;

        Vector3 offset = sample - eyeTransform.Origin;
        float distance = offset.Length();
        if (distance <= VisionEndpointTolerance)
        {
            return true;
        }

        if (maximumDistance > 0f && distance > maximumDistance)
        {
            return false;
        }

        Vector3 direction = offset / distance;
        Vector3 forward = -eyeTransform.Basis.Z.Normalized();
        Vector3 right = eyeTransform.Basis.X.Normalized();
        Vector3 up = eyeTransform.Basis.Y.Normalized();
        float horizontalRadians = Mathf.Abs(Mathf.Atan2(direction.Dot(right), direction.Dot(forward)));
        float verticalRadians = Mathf.Abs(Mathf.Atan2(direction.Dot(up), Mathf.Sqrt((direction.Dot(right) * direction.Dot(right)) + (direction.Dot(forward) * direction.Dot(forward)))));
        if (horizontalRadians > Mathf.DegToRad(HorizontalSensingHalfAngleDegrees) ||
            verticalRadians > Mathf.DegToRad(VerticalSensingHalfAngleDegrees))
        {
            return false;
        }

        var query = PhysicsRayQueryParameters3D.Create(eyeTransform.Origin, sample, VisionOcclusionMask, _selfCollisionExclusions);
        Dictionary hit = directSpaceState.IntersectRay(query);
        return hit.Count == 0 || hit["position"].AsVector3().DistanceTo(eyeTransform.Origin) >= distance - VisionEndpointTolerance;
    }

    private IVisualSubject? FindNearestVisualSubject()
    {
        for (Node? ancestor = this; ancestor is not null; ancestor = ancestor.GetParent())
        {
            if (ancestor is IVisualSubject subject)
            {
                return subject;
            }
        }

        return null;
    }

    private Node3D ResolveEyeOriginNode()
        => IsValidNode(EyeOrigin) && EyeOrigin!.IsInsideTree()
            ? EyeOrigin
            : throw new InvalidOperationException(
                $"{nameof(EyeOrigin)} must be a valid node inside the scene tree before a visual survey can resolve a direct space state.");

    private void PopulateSelfCollisionExclusions(IVisualSubject? selfSubject)
    {
        _selfCollisionExclusions.Clear();
        if (selfSubject is Node root)
        {
            AddCollisionObjectRids(root);
        }
    }

    private void AddCollisionObjectRids(Node root)
    {
        if (root is CollisionObject3D collisionObject)
        {
            _selfCollisionExclusions.Add(collisionObject.GetRid());
        }

        foreach (Node child in root.GetChildren())
        {
            AddCollisionObjectRids(child);
        }
    }

    private Node3D? ResolveLiveLookTargetNode()
        => _lookTarget is Node3D lookTarget && IsValidNode(lookTarget) && lookTarget.IsInsideTree()
            ? lookTarget
            : null;

    private Vector3 UpdateSaccadeLookPoint(double deltaSeconds)
    {
        float delta = (float)Math.Max(0.0, deltaSeconds);
        // The live target (or head-relative fallback) is independent of the random offset cadence.
        // Resolve it once per gaze evaluation; only offset selection remains on the polling clock.
        _saccadeAnchorGlobalPosition = ResolveWorldLookPoint();
        if (delta <= 0f)
        {
            // Recomposition follows the live anchor without selecting or ageing a saccade.
            return _saccadeAnchorGlobalPosition
                + (SaccadeAmplitude <= 0f || SaccadeSpeed <= 0f ? Vector3.Zero : _currentSaccadeOffsetGlobal);
        }

        if (!_hasSaccadeAnchor || _timeUntilSaccadeAnchorPoll <= 0f)
        {
            _hasSaccadeAnchor = true;
            _timeUntilSaccadeAnchorPoll = SaccadeInterval;
            _targetSaccadeOffsetGlobal = ResolveNextSaccadeOffset();
        }
        else
        {
            _timeUntilSaccadeAnchorPoll -= delta;
        }

        _currentSaccadeOffsetGlobal = SaccadeAmplitude <= 0f || SaccadeSpeed <= 0f
            ? Vector3.Zero
            : _currentSaccadeOffsetGlobal.MoveToward(
                _targetSaccadeOffsetGlobal,
                SaccadeSpeed * delta);

        return _saccadeAnchorGlobalPosition + _currentSaccadeOffsetGlobal;
    }

    internal Vector3 ResolveSaccadedLookPointForTesting(double deltaSeconds) => UpdateSaccadeLookPoint(deltaSeconds);

    private Vector3 ResolveNextSaccadeOffset()
    {
        float amplitude = SaccadeAmplitude;
        if (amplitude <= 0f)
        {
            return Vector3.Zero;
        }

        float angle = _saccadeRandom.RandfRange(0f, Mathf.Tau);
        float radius = Mathf.Sqrt(_saccadeRandom.Randf()) * amplitude;
        Transform3D eyeOriginTransform = ResolveEyeOriginGlobalTransform();
        Vector3 right = eyeOriginTransform.Basis.X.Normalized();
        Vector3 up = eyeOriginTransform.Basis.Y.Normalized();
        return (right * (Mathf.Cos(angle) * radius)) + (up * (Mathf.Sin(angle) * radius));
    }

    private Transform3D ResolveEyeOriginGlobalTransform()
        => EyeOrigin is Node3D eyeOrigin && IsValidNode(eyeOrigin) && eyeOrigin.IsInsideTree()
            ? eyeOrigin.GlobalTransform
            : Transform3D.Identity;

    /// <inheritdoc />
    public void SetLookTarget(VisualCue? target)
        => SetResolvedLookTarget(target, explicitlyAssigned: target is not null);

    private void SetResolvedLookTarget(VisualCue? target, bool explicitlyAssigned)
    {
        bool effectiveCueChanged = !AreSameNode(_lookTarget, target);
        if (!effectiveCueChanged && _lookTargetExplicitlyAssigned == explicitlyAssigned)
        {
            return;
        }

        VisualCue? previous = _lookTarget;
        _lookTarget = target;
        _lookTargetExplicitlyAssigned = explicitlyAssigned;
        _hasSaccadeAnchor = false;
        ScheduleDeferredRefresh();
        if (effectiveCueChanged)
        {
            Perceived?.Invoke(new LookTargetChangedPercept(previous, target));
        }
    }

    private static bool IsValidNode(Node? node) => node is not null && IsInstanceValid(node);

    /// <summary>
    /// Validates that the authored eye-node pair selects exactly one gaze backend: both
    /// <see cref="LeftEye"/> and <see cref="RightEye"/> assigned selects the transform backend,
    /// neither keeps the default blendshape backend, and exactly one is invalid authoring. This is
    /// the single inference rule shared by activation and runtime installer validation.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when exactly one eye node is assigned.</exception>
    public void ValidateEyeNodePairAuthoring()
    {
        bool hasLeftEye = IsValidNode(LeftEye);
        bool hasRightEye = IsValidNode(RightEye);
        if (hasLeftEye == hasRightEye)
        {
            return;
        }

        string assignedPropertyName = hasLeftEye ? nameof(LeftEye) : nameof(RightEye);
        string missingPropertyName = hasLeftEye ? nameof(RightEye) : nameof(LeftEye);
        throw new InvalidOperationException(
            $"{nameof(EyesBehaviour)} '{DescribeNodePath()}' requires '{nameof(LeftEye)}' and '{nameof(RightEye)}' "
            + $"to be assigned together to select the transform-driven gaze backend; '{missingPropertyName}' is not "
            + $"assigned to a valid node while '{assignedPropertyName}' is. Assign both eye nodes, or clear both to "
            + "keep the default blendshape backend.");
    }

    private string DescribeNodePath() => IsInsideTree() ? GetPath().ToString() : Name;

    private void DeactivateController()
    {
        InvalidatePendingGazeWork();
        if (_transformGaze is EyesTransformGaze transformGaze)
        {
            transformGaze.RestoreNeutralTransforms();
            _transformGaze = null;
        }

        _controller = null;
    }

    private static bool AreSameNode(Node? left, Node? right)
        => ReferenceEquals(left, right)
            || (left is not null
                && right is not null
                && IsInstanceValid(left)
                && IsInstanceValid(right)
                && left.GetInstanceId() == right.GetInstanceId());

    private VisualCue? ResolveConventionLookTarget()
    {
        Node? ancestor = this;
        while (ancestor is not null)
        {
            if (ancestor.FindChild("LookTarget", recursive: false, owned: false) is VisualCue lookTarget)
            {
                return lookTarget;
            }

            ancestor = ancestor.GetParent();
        }

        return null;
    }

    private Node3D? ResolveConventionEyeOrigin()
    {
        Node? ancestor = this;
        while (ancestor is not null)
        {
            Node3D? eyeOrigin = ResolveEyeOriginUnder(ancestor);
            if (eyeOrigin is not null)
            {
                return eyeOrigin;
            }

            ancestor = ancestor.GetParent();
        }

        return null;
    }

    private static Node3D? ResolveEyeOriginUnder(Node root)
    {
        Skeleton3D? skeleton = ResolveSingleSkeleton(root);
        return skeleton?.GetNodeOrNull<Node3D>("Head/Viewpoint");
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

    /// <inheritdoc />
    public void ClearLookTarget() => SetLookTarget(null);

    /// <summary>
    /// Refreshes eye parameters once after late scene overrides or test-driven target moves.
    /// </summary>
    public void RefreshLookParametersDeferred()
    {
        _deferredRefreshScheduled = false;
        if (!IsInsideTree())
        {
            return;
        }

        if (_transformGaze is not null)
        {
            // The transform backend recomposes against the current solved head pose without
            // advancing the smoothing or saccade state.
            ApplyLateGazeComposition(0d);
            return;
        }

        ProcessLookAndBlink(0d);
    }

    private void ScheduleDeferredRefresh()
    {
        if (_deferredRefreshScheduled || !IsInsideTree())
        {
            return;
        }

        _deferredRefreshScheduled = true;
        _ = CallDeferred(MethodName.RunScheduledRefresh, _bindingGeneration);
    }

    private void RunScheduledRefresh(long bindingGeneration)
    {
        if (bindingGeneration == _bindingGeneration && _deferredRefreshScheduled)
        {
            RefreshLookParametersDeferred();
        }
    }

    /// <summary>
    /// Starts a blink immediately through the runtime controller path.
    /// </summary>
    public void TriggerBlink() => _controller?.TriggerBlink();

    /// <summary>
    /// Gets the horizontal look seek time currently reported by the runtime controller's shared gaze state.
    /// </summary>
    public float GetHorizontalLookSeekTime()
        => _controller?.CurrentHorizontalSeekTime ?? EyesLookMath.NeutralSeekTimeSeconds;

    /// <summary>
    /// Gets the vertical look seek time currently reported by the runtime controller's shared gaze state.
    /// </summary>
    public float GetVerticalLookSeekTime()
        => _controller?.CurrentVerticalSeekTime ?? EyesLookMath.NeutralSeekTimeSeconds;

    /// <summary>
    /// Gets whether the runtime controller currently has a valid look target.
    /// </summary>
    public bool HasRuntimeLookTarget()
        => IsValidNode(_lookTarget);
}
