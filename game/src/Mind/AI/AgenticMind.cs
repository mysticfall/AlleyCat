using System.Collections.ObjectModel;
using System.Diagnostics;
using AlleyCat.Character;
using AlleyCat.Common;
using AlleyCat.Core;
using AlleyCat.Core.Logging;
using AlleyCat.Core.Threading;
using AlleyCat.Core.Time;
using AlleyCat.Mind.AI.Lore;
using AlleyCat.Mind.AI.Prompting;
using AlleyCat.Mind.AI.Provider;
using AlleyCat.Mind.AI.SceneStatus;
using AlleyCat.Mind.AI.Tool;
using AlleyCat.Mind.Attention;
using AlleyCat.Mind.Observation;
using AlleyCat.Navigation;
using AlleyCat.Scene;
using AlleyCat.Scene.MiniMap;
using AlleyCat.Templating;
using Godot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AgentObservation = AlleyCat.Mind.Observation.Observation;
using MindBase = AlleyCat.Mind.Mind;

namespace AlleyCat.Mind.AI;

/// <summary>
/// NPC mind that sustains one long-running agent session over its complete subjective timeline.
/// </summary>
[GlobalClass]
public partial class AgenticMind : MindBase
{
    private const string ScenarioContextKey = "scenario";

    /// <summary>
    /// Bootstrap input message the session owner sends with the first request for both chat-client kinds.
    /// </summary>
    internal const string SessionBootstrapInput = "Begin. Participate in the scene using the available tools.";

    private static readonly IReadOnlyDictionary<string, object?> _emptyRenderContext =
        new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>());

    private readonly SpeechTurnContinuationCoordinator _speechContinuations;
    private Func<AIDiagnosticsSettings> _diagnosticsSettingsLoader = AIDiagnosticsSettings.LoadOrDefault;

    /// <summary>
    /// Routes the wait gate's decision-payload dump through this session's diagnostics-settings loader, so the
    /// existing injection seam covers the transcript gate and the wait dump alike; the loader's default resolves
    /// production configuration identically to the base property.
    /// </summary>
    internal override AIDiagnosticsSettings WaitDiagnosticsSettings => _diagnosticsSettingsLoader();
    private Func<VisualContextMode> _visualContextModeLoader = VisualContextModeSettings.LoadOrDefault;
    private Func<MiniMapRenderer?> _miniMapRendererLoader = TryResolveDefaultMiniMapRenderer;
    private IReadOnlyDictionary<string, object?> _latestRenderContext = _emptyRenderContext;
    private volatile AgentSessionRunner? _activeRunner;
    private volatile MindRequestContextSource? _activeRequestContextSource;
    private volatile bool _sessionStarted;
    private volatile CoordinateNavigationController? _navigationController;

    /// <summary>
    /// Creates the mind with its session-scoped speech-turn and continuation correlation coordinator:
    /// the coordinator owns every concrete speech observation read for this node's single
    /// session.
    /// </summary>
    public AgenticMind()
    {
        _speechContinuations = new SpeechTurnContinuationCoordinator(this);
    }

    /// <summary>The runner of the currently executing session, or null outside session execution.</summary>
    internal AgentSessionRunner? ActiveRunner => _activeRunner;

    /// <summary>
    /// Editor-authored system prompt stack compiled and rendered exactly once per session.
    /// </summary>
    [ExportGroup("Prompt")]
    [Export]
    public PromptStack? SystemInstruction
    {
        get;
        set;
    }

    /// <summary>
    /// Editor-authored current-scene-status stack compiled and validated at session start, then rendered from a fresh
    /// typed snapshot at each later logical request boundary.
    /// </summary>
    [Export]
    public PromptStack CurrentSceneStatus { get; set; } = new();

    /// <summary>
    /// Backend factory used to create the session's chat client.
    /// </summary>
    [ExportGroup("Backend")]
    [Export]
    public ClientProvider? ClientProvider { get; set; } = new OpenAIClientProvider();

    /// <summary>
    /// Editor-authored manager resolving the scenario once at session start, or null when the feature is unused.
    /// </summary>
    /// <remarks>
    /// An unconfigured manager behaves exactly like a manager returning null.
    /// </remarks>
    [ExportGroup("Scenario")]
    [Export]
    public ScenarioManager? ScenarioManager
    {
        get; set;
    }

    /// <summary>
    /// Consecutive malformed model responses permitted before the session ends through its contained failure path.
    /// </summary>
    [ExportGroup("Recovery")]
    [Export(PropertyHint.Range, "1,100,1")]
    public int InvalidResponseRecoveryBudget { get; set; } = InvalidResponseRecoveryPolicy.DefaultConsecutiveFailureBudget;

    /// <summary>
    /// Delay in seconds before each fresh request after a malformed model response. The final value is reused when
    /// the configured recovery budget exceeds the number of delays.
    /// </summary>
    [Export]
    public float[] InvalidResponseRecoveryBackoffSeconds { get; set; } = [1f, 2f, 4f];

    /// <summary>
    /// Editor-authored extra tools bound to the session in addition to the production inventory.
    /// </summary>
    [ExportGroup("Tools")]
    [Export]
    public Godot.Collections.Array<AgentTool> Tools { get; set; } = [];

    /// <inheritdoc />
    public override void _Ready()
    {
        base._Ready();
        StartSession();
    }

    /// <summary>
    /// Starts the one session for this Mind's node lifetime — fire-and-forget with full containment: the session
    /// never crashes the scene, and failures are logged like any contained response failure. A
    /// process-wide <c>--no-ai</c> switch instead ends the session before it begins with one Information notice.
    /// </summary>
    private void StartSession()
    {
        if (IsNodeLifetimeEnded || _sessionStarted)
        {
            return;
        }

        // The suppression switch is process-wide and resolved once, so a suppressed mind can never legitimately
        // start a session later in its node lifetime: consuming the one-shot start guard here keeps it ended for
        // good and preserves the guard's simple semantics.
        _sessionStarted = true;

        if (AgentSessionSuppression.IsDisabled)
        {
            if (AgentSessionSuppression.TryBeginSuppressionNotice())
            {
                LogSessionSuppressed();
            }

            return;
        }

        _ = RunSessionUntilNodeExitAsync();
    }

    private async Task RunSessionUntilNodeExitAsync()
    {
        CancellationToken lifetimeToken = NodeLifetimeCancellationToken;
        ObservationDeliverySignalled += HandleObservationDeliverySignalled;
        SpeechSegmentLifecycleNotified += HandleSpeechSegmentLifecycleNotified;
        try
        {
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            Stopwatch runStopwatch = PipelineDebugLog.StartTimer();
            try
            {
                AgentSession session = await PrepareSessionAsync(sessionCancellation.Token);
                await ExecuteSessionAsync(session, sessionCancellation.Token);
            }
            finally
            {
                if (PipelineDebugLog.IsEnabled)
                {
                    PipelineDebugLog.LogOnlyLatency("Agent session ended after", runStopwatch);
                }
            }
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
            // Expected node-lifetime end of the session: quiet, never a backend failure.
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !lifetimeToken.IsCancellationRequested)
        {
            LogSessionFailure(ex);
        }
        finally
        {
            ObservationDeliverySignalled -= HandleObservationDeliverySignalled;
            SpeechSegmentLifecycleNotified -= HandleSpeechSegmentLifecycleNotified;
            _speechContinuations.ClearContinuationExpectations();
            ReleaseNavigationController();
        }
    }

    /// <summary>
    /// Prepares the session start sequence: assembles the render context on demand,
    /// resolves the scenario once with the freshly built core context, seals and renders the PromptStack exactly
    /// once, and creates the session's tools and chat client.
    /// </summary>
    internal async Task<AgentSession> PrepareSessionAsync(CancellationToken cancellationToken)
    {
        ClientProvider clientProvider = ClientProvider
            ?? throw new InvalidOperationException("AgenticMind requires a configured ClientProvider.");
        PromptStack systemInstruction = SystemInstruction
            ?? throw new InvalidOperationException("AgenticMind requires a configured SystemInstruction prompt stack.");
        PromptStack currentSceneStatus = CurrentSceneStatus
            ?? throw new InvalidOperationException("AgenticMind requires a configured CurrentSceneStatus prompt stack.");

        cancellationToken.ThrowIfCancellationRequested();
        ICharacter character = ResolveOwningCharacter();
        await WaitForComponentProjectionAsync(character, cancellationToken);
        ISceneContext scene = GetCurrentSceneContext();

        // Phase 1: core render context — every reserved key except 'scenario', including the unconditional player
        // context. Observations never enter the dictionary: they reach the model exclusively
        // through tool results and per-request event-timeline context.
        Dictionary<string, object?> coreContext = CreateCoreRenderContext(
            character,
            scene,
            GetContextEligibleAttentionIDs());

        // Phase 2: one manager query with the freshly assembled core context, then the scenario key.
        Scenario? scenario = ScenarioManager is not null
            ? await ScenarioManager.GetCurrentScenario(coreContext)
            : null;
        ScenarioContext sessionContext = new(character, scene, scenario);
        IReadOnlyDictionary<string, object?> renderContext = AddScenarioAndSeal(coreContext, scenario);

        PromptSectionBuildContext buildContext = new(Game.Instance, scene, character);
        ITemplate template = await systemInstruction.CompileAsync(buildContext, cancellationToken);
        var statusProjectors = SceneStatusProjectorRegistry.Discover(this);
        CompiledSceneStatusPrompt compiledCurrentSceneStatus = await currentSceneStatus.CompileSceneStatusAsync(
            buildContext,
            statusProjectors,
            cancellationToken);
        statusProjectors.ValidateProjections(CreateCurrentSceneStatusBuildContext(), currentSceneStatus.Sections ?? []);
        string instructions = await RenderAndPublishSystemInstruction(template, renderContext);

        IMainThreadDispatcher dispatcher = Game.Instance.GetRequiredService<IMainThreadDispatcher>();
        IGameClock clock = GameClock;
        ToolAdmissionBroker toolAdmission = new();
        // The mode resolves once here — from the injected loader — and stays fixed for this session;
        // the prepared session carries it for tool composition and request-context authoring.
        VisualContextMode visualContextMode = _visualContextModeLoader();
        MiniMapRenderer? miniMapRenderer = _miniMapRendererLoader();
        List<AITool> tools = CreateSessionTools(sessionContext, dispatcher, clock, toolAdmission, visualContextMode, miniMapRenderer);
        var invalidResponseRecoveryPolicy = new InvalidResponseRecoveryPolicy(
            InvalidResponseRecoveryBudget,
            [.. InvalidResponseRecoveryBackoffSeconds.Select(static seconds => TimeSpan.FromSeconds(seconds))]);

        AIDiagnosticsSettings diagnosticsSettings = _diagnosticsSettingsLoader();
        // The owning character's canonical identity reaches provider construction so that
        // provider-level per-character properties — slot pinning above all — derive from the subject character,
        // never from the shared provider resource.
        IChatClient chatClient = AIChatClientDiagnostics.Decorate(
            clientProvider.CreateChatClient(character.FullId),
            diagnosticsSettings,
            GameLoggerResolver.ResolveFactoryRequired);
        // The endpoint kind resolved at client construction reaches the session composition: it
        // stays fixed for the session and selects the visual-context transport path. A
        // provider that declares no kind speaks the OpenAI Responses default.
        OpenAIChatClientKind chatClientKind = clientProvider.EffectiveChatClientKind
            ?? OpenAIClientProvider.DefaultChatClientKind;
        IAgentSessionTranscriptSink transcriptSink = CreateTranscriptSink(
            diagnosticsSettings,
            character.Id,
            ResolveSessionTranscriptRootPath,
            GameLoggerResolver.ResolveRequired<MindSessionTranscriptRecorder>());

        return new AgentSession(
            sessionContext,
            instructions,
            [new ChatMessage(ChatRole.User, SessionBootstrapInput)],
            chatClient,
            tools,
            diagnosticsSettings.EnableReasoningLogging,
            invalidResponseRecoveryPolicy,
            toolAdmission,
            compiledCurrentSceneStatus,
            transcriptSink,
            visualContextMode,
            chatClientKind);
    }

    /// <summary>
    /// Holds session preparation until the owning character has built its component projection, so that
    /// composition-time capability checks — navigation tools, vision for visual context — see
    /// the character's installed components. Role installation adds the mind, whose <c>_Ready</c> starts the session,
    /// before the runtime subsystem installer refreshes the projection; a character that is not an
    /// <see cref="IComponentProjectionNotifier" />, or is already projected, continues at once. The wait is
    /// event-driven and ends with the session's cancellation (node lifetime).
    /// </summary>
    private static async Task WaitForComponentProjectionAsync(ICharacter character, CancellationToken cancellationToken)
    {
        if (character is not IComponentProjectionNotifier notifier || notifier.HasComponentProjection)
        {
            return;
        }

        // Asynchronous continuations keep the session from resuming inside the installer's refresh callback: it
        // resumes asynchronously on the main thread after the callback has returned, never inside it.
        TaskCompletionSource projected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnComponentsRefreshed()
        {
            _ = projected.TrySetResult();
        }

        notifier.ComponentsRefreshed += OnComponentsRefreshed;
        try
        {
            // Re-check after subscribing so a refresh between the first check and the subscription is not missed.
            if (notifier.HasComponentProjection)
            {
                return;
            }

            LogAwaitingComponentProjection(character);
            await using CancellationTokenRegistration registration = cancellationToken.Register(
                () => projected.TrySetCanceled(cancellationToken));
            await projected.Task;
        }
        finally
        {
            notifier.ComponentsRefreshed -= OnComponentsRefreshed;
        }
    }

    /// <summary>
    /// Executes the prepared session through the transcript-execution runner until node exit or contained failure.
    /// </summary>
    internal async Task ExecuteSessionAsync(AgentSession session, CancellationToken cancellationToken)
    {
        MindRequestContextSource requestContextSource = new(
            this,
            session,
            _speechContinuations,
            Game.Instance.GetRequiredService<IMainThreadDispatcher>());
        AgentSessionRunner runner = new(
            session.ChatClient,
            session.Instructions,
            session.RunMessages,
            session.Tools,
            GameLoggerResolver.ResolveRequired<AgenticMind>(),
            session.EnableReasoningLogging,
            invalidResponseRecoveryPolicy: session.InvalidResponseRecoveryPolicy,
            requestContextSource: requestContextSource,
            transcriptSink: session.TranscriptSink,
            parkUntilNextTurn: ParkSessionThroughWaitGateAsync);
        session.ToolAdmission.AttachRunner(runner);
        _activeRunner = runner;
        _activeRequestContextSource = requestContextSource;
        try
        {
            await runner.RunAsync(cancellationToken);
        }
        finally
        {
            _activeRunner = null;
            _activeRequestContextSource = null;
        }
    }

    /// <summary>
    /// Parks a session between turns through the same decision-wait gate an explicit <c>wait</c> invocation runs:
    /// the runner calls this after a settled batch committed an in-game action without a chain opt-out,
    /// and the returned payload-free result message becomes the fabricated wait exchange's result — the exact
    /// shape the wait tool composes, so the model's history reads the pause as its own wait.
    /// </summary>
    private async Task<string> ParkSessionThroughWaitGateAsync(CancellationToken cancellationToken)
    {
        IGameClock clock = GameClock;
        double startedAtSeconds = clock.NowSeconds;
        WaitOutcome outcome = await WaitForNextTurnAsync(cancellationToken).ConfigureAwait(false);
        double finishedAtSeconds = clock.NowSeconds;
        return WaitTool.ComposeResultMessage(
            outcome,
            Math.Max(0d, finishedAtSeconds - startedAtSeconds),
            finishedAtSeconds);
    }

    /// <summary>
    /// Bridges Mind's urgency-aware delivery signal into the session runtime.
    /// Scheduling is deliberately payload-free: every event remains in Mind's persistent timeline and is rendered
    /// only by the canonical request-context source. Freshness alone invalidates stale work; ordinary pressure waits
    /// for the session's next natural request boundary and clears only after context confirmation.
    /// </summary>
    private void HandleObservationDeliverySignalled(ObservationDeliverySignal signal)
    {
        if (IsNodeLifetimeEnded)
        {
            return;
        }

        AgentSessionRunner? runner = _activeRunner;
        if (runner is null)
        {
            // Before the session's runner exists — or after it ended — nothing can be invalidated. Mind retains
            // its scheduling pressure until a valid provider response confirms a future request context.
            return;
        }

        if (signal.Urgency is ObservationDeliveryUrgency.Fresh)
        {
            // A fresh invalidation supersedes the current logical request, so its auto-mode
            // fabricated visual-context exchange ends with it: the replacement request rebuilds the exchange from
            // fresh captures instead of reusing it.
            _activeRequestContextSource?.NoteVisualContextSuperseded();
            // A wait owns its normal completion and therefore is not cancelled. The following replacement request
            // rematerialises the timeline instead of receiving a rendered observation payload.
            IReadOnlySet<SpeechContinuationKey> readyContinuations = _speechContinuations.GetReadyContinuationKeys();
            if (!signal.WaitOwned && readyContinuations.Count > 0)
            {
                runner.InvalidateForFreshTurn(readyContinuations);
            }
            else
            {
                runner.InvalidateForFreshTurn(cancelActivePhase: !signal.WaitOwned);
            }
        }
    }

    private void HandleSpeechSegmentLifecycleNotified(SpeechSegmentLifecycleNotification notification)
    {
        if (IsNodeLifetimeEnded)
        {
            return;
        }

        _speechContinuations.HandleLifecycleNotification(notification);
    }

    internal List<AITool> CreateSessionTools(
        ScenarioContext context,
        IMainThreadDispatcher dispatcher,
        IGameClock clock,
        ToolAdmissionBroker toolAdmission,
        VisualContextMode visualContextMode,
        MiniMapRenderer? miniMapRenderer)
    {
        // Concrete capabilities bind typed to their concrete tool here at composition:
        // Speech-admission arbitration reaches only the speak tool; canonical request context owns all observation
        // delivery rather than the common tool session.
        SpeechTool speechTool = new(toolAdmission);
        WaitTool waitTool = new();
        // The read-only lore tool binds its trusted observer/content scope and typed lore dependencies at this
        // composition boundary: the model supplies entry IDs only, never an observer, content root,
        // or source path.
        ReadLoreTool readLoreTool = new(
            Game.Instance.GetRequiredService<ILoreQueryService>(),
            Game.Instance.GetRequiredService<ILorePromptFormatter>(),
            GameLoggerResolver.ResolveRequired<ReadLoreTool>());
        AgentToolSession sessionServices = new(context, this, clock);
        // Composition registers the speak tool's per-function phase policy: its invocation phase
        // executes under admission arbitration, and the runner consults only this generic descriptor — never a
        // concrete tool, function name, or tool type. The production inventory is available without scene-authored
        // configuration; authored entries add extra or test tools alongside it.
        List<AITool> functions =
        [
            AgentSessionPhasePolicy.AdmissionArbitration.Bind(BindSessionParking(
                speechTool,
                speechTool.CreateFunction(context, this, dispatcher, sessionServices))),
            AgentSessionParkingPolicy.SessionParkRepresentation.Bind(
                waitTool.CreateFunction(context, this, dispatcher, sessionServices)),
            BindSessionParking(readLoreTool, readLoreTool.CreateFunction(context, this, dispatcher, sessionServices)),
        ];
        if (visualContextMode != VisualContextMode.Off)
        {
            // The two zero-argument visual tools join the production inventory in `tools` and
            // `auto` modes alike — a model-initiated call under `auto` behaves exactly as in `tools` mode. Both
            // bind their subject through the trusted session context and their typed capture dependencies here at
            // composition; `off` composes neither, so a model attempt hits the generic unknown-tool rejection.
            MinimapTool minimapTool = new(miniMapRenderer, GameLoggerResolver.ResolveRequired<MinimapTool>());
            CaptureViewTool captureViewTool = new(GameLoggerResolver.ResolveRequired<CaptureViewTool>());
            functions.Add(BindSessionParking(minimapTool, minimapTool.CreateFunction(context, this, dispatcher, sessionServices)));
            functions.Add(BindSessionParking(captureViewTool, captureViewTool.CreateFunction(context, this, dispatcher, sessionServices)));
        }

        if (TryResolveNavigation(context.Character, out INavigation? navigation))
        {
            // The coordinate navigation tools join the inventory only for a subject exposing
            // navigation at composition, bound to that navigation (trusted binding — the model supplies no
            // identity); otherwise they are absent and a model call hits the generic unknown-tool rejection. Their
            // outcomes travel through Mind's queue into the scene-update exchange, polled each frame.
            CoordinateNavigationController controller = new(
                navigation!,
                new GodotCoordinateNavigationEnvironment(context.Character, navigation!),
                EnqueueObservation);
            _navigationController = controller;
            foreach (AgentTool navigationTool in (AgentTool[])
                [new WalkToTool(controller), new TurnToTool(controller), new StopTool(controller)])
            {
                functions.Add(BindSessionParking(
                    navigationTool,
                    navigationTool.CreateFunction(context, this, dispatcher, sessionServices)));
            }
        }

        // The stance and gait tools bind the character's own catalogue and variant control
        // here, so the model supplies only an entry id. They are informational for parking purposes and never pause
        // the session.
        foreach (AnimationPreferenceTool animationTool in CreateAnimationPreferenceTools(context.Character))
        {
            functions.Add(BindSessionParking(
                animationTool,
                animationTool.CreateFunction(context, this, dispatcher, sessionServices)));
        }

        foreach (AgentTool? extra in Tools)
        {
            if (extra is not null)
            {
                functions.Add(BindSessionParking(extra, extra.CreateFunction(context, this, dispatcher, sessionServices)));
            }
        }

        return functions;
    }

    /// <summary>
    /// Binds an authored tool's session-parking policy to its composed function: a tool authored with
    /// <c>ParksSessionByDefault</c> — today the speech tool, whose invocation commits speech through the voice
    /// admission path — parks the session through the decision-wait gate after a settled batch unless the
    /// invocation opted out through <c>chain</c>. Informational tools bind no parking policy. The binding rides
    /// inside the phase-policy wrapper so the runner's outermost phase inspection is unchanged.
    /// </summary>
    internal static AIFunction BindSessionParking(AgentTool tool, AIFunction function)
        => tool.ParksSessionByDefault ? AgentSessionParkingPolicy.SessionParking.Bind(function) : function;

    /// <summary>
    /// Resolves the subject's navigation for composition: present only when the character, as an
    /// <see cref="INavigator" />, resolves exactly one <see cref="INavigation" /> component at composition time.
    /// </summary>
    internal static bool TryResolveNavigation(ICharacter character, out INavigation? navigation)
    {
        ArgumentNullException.ThrowIfNull(character);
        return character.TryGetComponent(out navigation) && navigation is not null;
    }

    /// <summary>
    /// Delivers the outcomes of moves started by this session's coordinate navigation tools
    /// on the main thread, where the navigation system commits its terminal records.
    /// </summary>
    public override void _Process(double delta)
    {
        base._Process(delta);
        if (!IsNodeLifetimeEnded)
        {
            _navigationController?.Poll();
        }
    }

    /// <summary>
    /// Detaches the ended session's navigation controller and releases it on the main thread, where navigation state is
    /// owned: its active move is cancelled and its outcome records acknowledged (bounded store).
    /// </summary>
    private void ReleaseNavigationController()
    {
        CoordinateNavigationController? controller = _navigationController;
        _navigationController = null;
        if (controller is not null)
        {
            Callable.From(controller.Release).CallDeferred();
        }
    }

    /// <summary>The navigation controller of the running session, or null when its subject cannot navigate.</summary>
    internal CoordinateNavigationController? NavigationController => _navigationController;

    /// <summary>
    /// Creates the <c>change_stance</c> and <c>change_gait</c> tools bound to the character's variant control,
    /// or none when the character has no animation catalogue or no variant
    /// control.
    /// </summary>
    internal static IReadOnlyList<AnimationPreferenceTool> CreateAnimationPreferenceTools(ICharacter character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return character is Character.Character node
            && node.Navigation is Animations.IAnimationVariantControl control
            && node.GetChildren().OfType<Animations.AnimationCatalogue>().Count() == 1
            ? [new ChangeStanceTool(control), new ChangeGaitTool(control)]
            : [];
    }

    /// <summary>
    /// Creates the session's transcript sink: the filesystem recorder when session transcript logging
    /// is enabled, or the null-object sink that performs no file input or output when disabled. The toggle is
    /// independent of <c>EnableRequestResponseLogging</c>: enabling either never enables the other.
    /// </summary>
    internal static IAgentSessionTranscriptSink CreateTranscriptSink(
        AIDiagnosticsSettings settings,
        string characterId,
        Func<string> rootPathResolver,
        ILogger logger)
        => settings.EnableSessionTranscriptLogging
            ? new MindSessionTranscriptRecorder(characterId, rootPathResolver, logger)
            : NullAgentSessionTranscriptSink.Instance;

    /// <summary>
    /// Resolves the transcript root's physical path through Godot project settings; kept behind an injectable
    /// resolver so the recorder itself stays free of Godot types.
    /// </summary>
    private static string ResolveSessionTranscriptRootPath()
        => ProjectSettings.GlobalizePath(MindSessionTranscriptRecorder.UserRootPath);

    internal static IReadOnlyDictionary<string, object?> CreateRenderContext(
        ICharacter character,
        ISceneContext scene,
        IReadOnlyList<string>? attentionEligibleFullIDs = null,
        Scenario? scenario = null)
    {
        Dictionary<string, object?> coreContext = CreateCoreRenderContext(
            character,
            scene,
            attentionEligibleFullIDs);
        return AddScenarioAndSeal(coreContext, scenario);
    }

    /// <summary>
    /// Builds the phase-one core render context: every reserved key except <c>scenario</c>.
    /// </summary>
    /// <remarks>
    /// The returned dictionary is intentionally left mutable and scenario-less: scenario managers receive it as their
    /// template context, and the session flow seals it with the <c>scenario</c> key afterwards. Entries hold the raw
    /// <see cref="ICharacter" /> instances, whose template surface the curated member-access policy seals to exactly
    /// <c>FullId</c>, so sensitive character members stay unreachable from templates by construction. Observations
    /// are never placed in the dictionary: they reach the model exclusively through tool
    /// results and per-request event-timeline context.
    /// </remarks>
    internal static Dictionary<string, object?> CreateCoreRenderContext(
        ICharacter character,
        ISceneContext scene,
        IReadOnlyList<string>? attentionEligibleFullIDs)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(scene);

        ValidateSceneCharacterIdentity(character);
        if (!ReferenceEquals(scene.Find(character.FullId), character))
        {
            throw new InvalidOperationException(
                $"AgenticMind owning character '{character.FullId}' is absent from the current scene context.");
        }

        if (attentionEligibleFullIDs is null)
        {
            foreach (ICharacter subject in scene.Characters)
            {
                ValidateSceneCharacterIdentity(subject);
            }
        }

        // Included characters are stored as their resolved instances so the owner keeps its single instance in both
        // context locations, and only genuinely distinct characters sharing an exact FullId trip the duplicate guard.
        SortedDictionary<string, ICharacter> included = new(StringComparer.Ordinal)
        {
            [character.FullId] = character,
        };
        foreach (string fullID in attentionEligibleFullIDs ?? [.. scene.Characters.Select(static subject => subject.FullId)])
        {
            IdentityValidator.ValidateFullId(fullID, nameof(attentionEligibleFullIDs));
            if (scene.Find(fullID) is not ICharacter includedCharacter)
            {
                continue;
            }

            ValidateIncludedCharacterIdentity(includedCharacter, fullID);
            if (!included.TryAdd(fullID, includedCharacter) && !ReferenceEquals(included[fullID], includedCharacter))
            {
                throw new InvalidOperationException($"Foreground context contains duplicate exact FullId '{fullID}'.");
            }
        }

        Dictionary<string, object?> characterEntries = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, ICharacter> entry in included)
        {
            characterEntries.Add(entry.Key, entry.Value);
        }

        // The player context is mandatory and unconditional: reuse the attention-included character when present,
        // otherwise use the scene player directly. 'characters' stays attention-gated and may omit the player.
        ICharacter player = scene.Player;
        ICharacter playerCharacter = characterEntries.TryGetValue(player.FullId, out object? includedPlayer)
            ? (ICharacter)includedPlayer!
            : player;

        Dictionary<string, object?> context = new(StringComparer.Ordinal)
        {
            ["character"] = character,
            ["characters"] = new ReadOnlyDictionary<string, object?>(characterEntries),
            ["player"] = playerCharacter,
        };

        return context;
    }

    /// <summary>
    /// Seals the core render context with the session's scenario key and freezes it for publication.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> AddScenarioAndSeal(
        Dictionary<string, object?> coreContext,
        Scenario? scenario)
        => coreContext.TryAdd(ScenarioContextKey, scenario)
            ? new ReadOnlyDictionary<string, object?>(coreContext)
            : throw new InvalidOperationException(
                $"Core render context already contains the reserved '{ScenarioContextKey}' key.");

    private static void ValidateIncludedCharacterIdentity(ICharacter character, string expectedFullID)
    {
        try
        {
            IdentityValidator.Validate(character, "character");
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                $"Foreground contextual subject has invalid identity '{character.FullId}'.",
                exception);
        }

        if (!string.Equals(character.FullId, expectedFullID, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Foreground contextual subject resolved for '{expectedFullID}' reported mismatched identity '{character.FullId}'.");
        }
    }

    private static void ValidateSceneCharacterIdentity(ICharacter character)
    {
        string fullId = character.FullId;
        try
        {
            IdentityValidator.Validate(character, nameof(character));
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                $"Scene character context has invalid identity '{fullId}'. Context assembly requires matching canonical Type, ID, and FullId values.",
                exception);
        }
    }

    internal static async Task<string> RenderSystemInstruction(
        ITemplate template,
        IReadOnlyDictionary<string, object?> context)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(context);
        return await template.RenderAsync(context);
    }

    internal IReadOnlyDictionary<string, object?> GetLatestRenderContext()
        => Volatile.Read(ref _latestRenderContext);

    internal async Task<string> RenderAndPublishSystemInstruction(
        ITemplate template,
        IReadOnlyDictionary<string, object?> context)
    {
        string instructions = await RenderSystemInstruction(template, context);
        _ = Interlocked.Exchange(ref _latestRenderContext, context);
        return instructions;
    }

    /// <summary>
    /// Captures fresh request-scoped scene state without touching the session-fixed scenario context or scenario.
    /// </summary>
    internal SceneStatusBuildContext CreateCurrentSceneStatusBuildContext()
    {
        ProcessRetainedObservationExpiry();
        ISceneContext scene = GetCurrentSceneContext();
        ICharacter character = ResolveOwningCharacter();
        AttentionSnapshot attention = GetAttentionSnapshot();
        IReadOnlyList<AcceptedObservationEntry> retainedLog = GetRetainedObservationSnapshot();
        IReadOnlyList<AcceptedObservationEntry> eventTimeline = GetPersistentEventTimelineSnapshot();
        double timestamp = GameClock.NowSeconds;
        return new SceneStatusBuildContext(character, scene, attention, retainedLog, eventTimeline, timestamp);
    }

    /// <summary>
    /// Renders the session-start compiled current-scene-status stack with a fresh typed snapshot. This deliberately
    /// leaves request attachment to the subsequent AgentSessionRunner integration task.
    /// </summary>
    internal async Task<string> RenderCurrentSceneStatusAsync(
        AgentSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        SceneStatusBuildContext context = CreateCurrentSceneStatusBuildContext();
        context = await WithAttendedLoreDescriptionsAsync(context, cancellationToken);
        return await session.CurrentSceneStatus.RenderAsync(context, cancellationToken);
    }

    /// <summary>
    /// Enriches one scene-status snapshot with the attended characters' authored lore descriptions:
    /// each resolved asynchronously through the shared cached resolver, with failures leaving that character's
    /// summary bare — the render never blocks or fails on lore.
    /// </summary>
    private static async Task<SceneStatusBuildContext> WithAttendedLoreDescriptionsAsync(
        SceneStatusBuildContext context,
        CancellationToken cancellationToken)
    {
        if (context.Attention.Values.Count == 0)
        {
            return context;
        }

        ILoreQueryService? queryService;
        try
        {
            queryService = Game.Instance.GetRequiredService<ILoreQueryService>();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogLoreDescriptionResolutionFailure(exception);
            return context;
        }

        Dictionary<string, string> descriptions = new(StringComparer.Ordinal);
        foreach (string fullId in context.Attention.Values.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? description = await CharacterLoreDescriptions.ResolveAsync(
                queryService,
                context.Character.FullId,
                context.Scene.Content,
                fullId,
                cancellationToken);
            if (description is not null)
            {
                descriptions[fullId] = description;
            }
        }

        return descriptions.Count == 0 ? context : context.WithLoreDescriptions(descriptions);
    }

    private static void LogLoreDescriptionResolutionFailure(Exception exception)
        => GameLoggerResolver.ResolveRequired<AgenticMind>().LogWarning(
            exception,
            "Resolving the lore query service for the attended-character scene status failed; attended-character "
            + "summaries render without lore descriptions.");

    /// <summary>
    /// Composes Mind's synthetic scene-update delivery and fresh scene status into the generic runner
    /// request-context boundary. The source owns the delivered event watermark; it never
    /// exposes Mind, projectors, observations, or tools to <see cref="AgentSessionRunner" />. In <c>auto</c>
    /// visual-context mode it also fabricates the per-logical-request visual-context exchange,
    /// captured on the main thread and presented immediately before the fresh current-scene message.
    /// </summary>
    private sealed class MindRequestContextSource(
        AgenticMind mind,
        AgentSession session,
        SpeechTurnContinuationCoordinator continuations,
        IMainThreadDispatcher dispatcher) : IAgentRequestContextSource
    {
        private readonly Lock _watermarkLock = new();
        private long _deliveredEventSequenceID;
        private long _syntheticCallSequence;
        private long _fabricatedVisualCallSequence;
        private long _visualContextGeneration;
        private IReadOnlyList<ChatMessage>? _visualContextExchange;
        private long _visualContextExchangeGeneration = -1;

        public async ValueTask<AgentRequestContext> MaterialiseAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                await continuations.WaitForPresentationEligibilityAsync(cancellationToken);
                IReadOnlyList<AcceptedObservationEntry> timeline = mind.GetPersistentEventTimelineSnapshot();
                long eventWatermark = timeline.Count == 0 ? 0 : timeline[^1].SequenceID;
                if (!continuations.TryPresentThrough(eventWatermark, timeline))
                {
                    // A lifecycle cue was registered between eligibility sampling and timeline capture. It belongs
                    // to the same request boundary, so wait for its committed event before rendering anything.
                    continue;
                }

                long delivered;
                lock (_watermarkLock)
                {
                    delivered = _deliveredEventSequenceID;
                }

                // Every pending observation consolidates into exactly one runtime-authored synthetic exchange;
                // nothing pending creates no exchange. Event times render relative to this
                // request's composition moment.
                IReadOnlyList<ChatMessage> delivery = await SyntheticSceneUpdateExchange.BuildAsync(
                    timeline,
                    delivered,
                    session.Context.Character,
                    NextSyntheticCallId(),
                    mind.GameClock.NowSeconds);

                // Auto mode captures both images per logical request and fabricates exactly one
                // synthetic visual-context exchange — reused across that request's transport retries and recovery
                // rematerialisations — immediately before the fresh current-scene message, after any scene-update
                // exchange. Every other mode fabricates nothing.
                IReadOnlyList<ChatMessage>? visualContext = session.VisualContextMode == VisualContextMode.Auto
                    ? await BuildVisualContextExchangeAsync(cancellationToken)
                    : null;

                // The fresh current-scene message renders last, after every retained exchange.
                string sceneStatus = await mind.RenderCurrentSceneStatusAsync(session, cancellationToken);

                IReadOnlyList<AcceptedObservationEntry> accepted = mind.GetAcceptedObservationLogSnapshot();
                long schedulingWatermark = accepted.Count == 0 ? 0 : accepted[^1].SequenceID;
                var confirmation = new Confirmation(eventWatermark, schedulingWatermark);
                return new AgentRequestContext(
                    delivery,
                    visualContext is null
                        ? [new ChatMessage(ChatRole.User, sceneStatus)]
                        : [.. visualContext, new ChatMessage(ChatRole.User, sceneStatus)],
                    confirmation);
            }
        }

        /// <summary>
        /// Builds or reuses the current logical request's fabricated auto-mode visual-context exchange: the exchange of
        /// the pending request is reused by its transport retries and recovery
        /// rematerialisations, while an accepted response or a fresh-turn invalidation supersedes it — through
        /// <see cref="Confirm" /> or <see cref="NoteVisualContextSuperseded" /> — so the next logical request
        /// rebuilds from fresh captures. A mid-build supersede is detected through the generation tag and discards
        /// the stale build. Each failed capture is omitted — its fabricated call is not composed — with a logged
        /// warning and the turn proceeds; a cycle where nothing captured successfully presents no fabricated
        /// exchange. The exchange is a per-request suffix presentation only: it is never appended to the retained
        /// transcript, so its images never outlive the request cycle that created them.
        /// </summary>
        private async Task<IReadOnlyList<ChatMessage>?> BuildVisualContextExchangeAsync(CancellationToken cancellationToken)
        {
            long generation = Volatile.Read(ref _visualContextGeneration);
            IReadOnlyList<ChatMessage>? reusable = _visualContextExchange;
            if (reusable is not null && Volatile.Read(ref _visualContextExchangeGeneration) == generation)
            {
                return reusable;
            }

            ICharacter subject = session.Context.Character;
            IGameClock clock = mind.GameClock;
            ILogger logger = GameLoggerResolver.ResolveRequired<AgenticMind>();
            List<VisualContextImage> images = [];

            MiniMapRenderer? renderer = mind.ResolveSessionMiniMapRenderer();
            if (renderer is null)
            {
                LogCaptureOmission(logger, VisualContextImageKind.Minimap, "the minimap renderer service is unavailable");
            }
            else
            {
                VisualContextCaptureOutcome minimap = default;
                await dispatcher.InvokeAsync(
                    token =>
                    {
                        token.ThrowIfCancellationRequested();
                        minimap = VisualContextCapture.TryRenderMinimap(renderer, subject, clock);
                        return ValueTask.CompletedTask;
                    },
                    cancellationToken);
                if (minimap.Image is { } minimapImage)
                {
                    images.Add(minimapImage);
                }
                else
                {
                    LogCaptureOmission(logger, VisualContextImageKind.Minimap, minimap.Failure);
                }
            }

            VisualContextCaptureOutcome view = default;
            await dispatcher.InvokeAsync(
                async token => view = await VisualContextCapture.TryCaptureViewAsync(subject, clock, token),
                cancellationToken);
            if (view.Image is { } viewImage)
            {
                images.Add(viewImage);
            }
            else
            {
                LogCaptureOmission(logger, VisualContextImageKind.View, view.Failure);
            }

            // The subject's own head-direction line composes on the Godot thread from the same
            // derivation the tool delivered-results use, so the auto-mode fabricated exchange presents exactly
            // the content a model-initiated tool call would. The captured view additionally carries its visible
            // cues' own descriptions from the vision layer's latest survey snapshot.
            IReadOnlyList<string> subjectHeadDirectionLines = VisualContextGaze.NoLines;
            IReadOnlyList<string> visibleCueDescriptionLines = VisualContextGaze.NoLines;
            if (images.Count != 0)
            {
                await dispatcher.InvokeAsync(
                    async token =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            subjectHeadDirectionLines = VisualContextGaze.ComposeSubjectHeadDirectionLines(subject);
                            visibleCueDescriptionLines = await VisibleCueDescriptions.ComposeLinesAsync(
                                subject,
                                session.Context.SceneContext,
                                token);
                        }
                        catch (Exception exception)
                        {
                            LogGazeOrientationOmission(logger, exception);
                        }
                    },
                    cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ChatMessage>? exchange = images.Count == 0
                ? null
                : VisualContextAutoExchange.Compose(
                    images,
                    session.ChatClientKind,
                    NextFabricatedVisualCallId,
                    subjectHeadDirectionLines,
                    visibleCueDescriptionLines);
            _visualContextExchange = exchange;
            Volatile.Write(ref _visualContextExchangeGeneration, generation);
            return exchange;
        }

        private void LogCaptureOmission(ILogger logger, VisualContextImageKind kind, string? failure)
            => logger.LogWarning(
                "Omitting the auto-mode {Kind} visual context for character '{CharacterId}': {Failure}. "
                    + "The request proceeds without it.",
                VisualContextImage.DescribeKind(kind),
                session.Context.Character.Id,
                failure ?? "the capture failed");

        private void LogGazeOrientationOmission(ILogger logger, Exception exception)
            => logger.LogWarning(
                exception,
                "Composing the view descriptors for character '{CharacterId}' failed; the fabricated "
                    + "visual-context exchange proceeds without them.",
                session.Context.Character.Id);

        /// <summary>
        /// Ends the pending logical request's fabricated visual-context exchange: called on a
        /// fresh-turn invalidation, whose replacement request is a new logical request that rebuilds from fresh
        /// captures.
        /// </summary>
        internal void NoteVisualContextSuperseded()
            => Interlocked.Increment(ref _visualContextGeneration);

        public void Retain(object? confirmation)
        {
            // Delivery marking is irrevocable and happens exactly when the runner appends the synthetic exchange to
            // the retained transcript: retries, invalid-response recovery, and fresh replacement
            // requests never redeliver what this advanced past.
            if (confirmation is not Confirmation snapshot)
            {
                return;
            }

            lock (_watermarkLock)
            {
                _deliveredEventSequenceID = Math.Max(_deliveredEventSequenceID, snapshot.EventSequenceID);
            }
        }

        public void Confirm(object? confirmation)
        {
            if (confirmation is not Confirmation snapshot)
            {
                return;
            }

            mind.ConfirmProviderRequestContext(snapshot.SchedulingSequenceID);
            continuations.ConfirmThrough(snapshot.EventSequenceID);
            // The accepted response completes the logical request, so its auto-mode fabricated visual-context
            // exchange ends with it: the next logical request rebuilds from fresh captures.
            NoteVisualContextSuperseded();
        }

        public void Discard(object? confirmation)
        {
            if (confirmation is Confirmation snapshot)
            {
                continuations.DiscardPresentation(snapshot.EventSequenceID);
            }
        }

        /// <summary>
        /// Draws the next synthetic call ID from the session's distinct namespace. IDs only need
        /// uniqueness within the session, so a materialisation that is superseded before its request is built may
        /// consume its ID without delivery.
        /// </summary>
        private string NextSyntheticCallId()
        {
            long sequence;
            lock (_watermarkLock)
            {
                sequence = ++_syntheticCallSequence;
            }

            return SyntheticSceneUpdateExchange.FormatCallId(sequence);
        }

        /// <summary>
        /// Draws the next fabricated visual-context call ID from its distinct sub-namespace of the synthetic
        /// call-ID namespace: the prefix can never collide with a real tool call ID or
        /// a <c>scene_update</c> ID, and a superseded build may consume its ID without delivery.
        /// </summary>
        private string NextFabricatedVisualCallId()
        {
            long sequence;
            lock (_watermarkLock)
            {
                sequence = ++_fabricatedVisualCallSequence;
            }

            return VisualContextAutoExchange.FormatCallId(sequence);
        }

        private readonly record struct Confirmation(long EventSequenceID, long SchedulingSequenceID);
    }

    /// <inheritdoc />
    protected override void OnObservationIngested(AgentObservation observation)
    {
        base.OnObservationIngested(observation);
        _speechContinuations.NotifyObservationAccepted(observation);
    }

    private static void LogSessionFailure(Exception exception)
    {
        if (GameLoggerResolver.TryResolve(out ILogger<AgenticMind>? logger) && logger is not null)
        {
            logger.LogError(exception, "AgenticMind agent session failed.");
        }
    }

    private static void LogAwaitingComponentProjection(ICharacter character)
    {
        if (GameLoggerResolver.TryResolve(out ILogger<AgenticMind>? logger) && logger is not null)
        {
            logger.LogInformation(
                "Agent session preparation for character '{CharacterId}' is waiting for its component projection.",
                character.Id);
        }
    }

    private static void LogSessionSuppressed()
    {
        if (GameLoggerResolver.TryResolve(out ILogger<AgenticMind>? logger) && logger is not null)
        {
            logger.LogInformation(
                "Agent sessions are suppressed process-wide by the '{NoAISwitch}' command-line switch; "
                + "no LLM requests will be made.",
                AgentSessionSuppression.NoAISwitch);
        }
    }

    internal void SetDiagnosticsSettingsLoaderForTesting(Func<AIDiagnosticsSettings> diagnosticsSettingsLoader)
    {
        ArgumentNullException.ThrowIfNull(diagnosticsSettingsLoader);
        _diagnosticsSettingsLoader = diagnosticsSettingsLoader;
    }

    /// <summary>
    /// Internal test seam for the session-fixed mode resolution: replaces the loader consulted
    /// exactly once at session start. Not public API and not game configuration.
    /// </summary>
    internal void SetVisualContextModeLoaderForTesting(Func<VisualContextMode> visualContextModeLoader)
    {
        ArgumentNullException.ThrowIfNull(visualContextModeLoader);
        _visualContextModeLoader = visualContextModeLoader;
    }

    /// <summary>
    /// Resolves the minimap renderer service for this session's visual context: once for
    /// <c>tools</c>-mode composition and per capture in <c>auto</c> mode. A null renderer is a legal contained
    /// degradation, never a session failure.
    /// </summary>
    internal MiniMapRenderer? ResolveSessionMiniMapRenderer() => _miniMapRendererLoader();

    private static MiniMapRenderer? TryResolveDefaultMiniMapRenderer()
    {
        try
        {
            return Game.Instance.GetService<MiniMapRenderer>();
        }
        catch (InvalidOperationException)
        {
            // Visual context is optional gameplay plumbing: isolated contexts without the Game service provider
            // run with the renderer unavailable, and every capture degrades to a contained failure.
            return null;
        }
    }

    /// <summary>
    /// Internal test seam for the renderer resolution: replaces the loader consulted at session start and
    /// per auto-mode capture. Not public API and not game configuration.
    /// </summary>
    internal void SetMiniMapRendererLoaderForTesting(Func<MiniMapRenderer?> miniMapRendererLoader)
    {
        ArgumentNullException.ThrowIfNull(miniMapRendererLoader);
        _miniMapRendererLoader = miniMapRendererLoader;
    }

    /// <summary>
    /// Prepared session state captured once at session start: the trusted binding, the rendered
    /// system instruction, the session-owner bootstrap input message, the decorated chat client, the bound
    /// tools, the tool-admission carrier whose runner is attached at execution, the session transcript sink,
    /// the session-fixed visual-context mode, and the effective chat client
    /// kind resolved at client construction, which selects the transport path.
    /// </summary>
    internal sealed record AgentSession(
        ScenarioContext Context,
        string Instructions,
        IReadOnlyList<ChatMessage> RunMessages,
        IChatClient ChatClient,
        IList<AITool> Tools,
        bool EnableReasoningLogging,
        IInvalidResponseRecoveryPolicy InvalidResponseRecoveryPolicy,
        ToolAdmissionBroker ToolAdmission,
        CompiledSceneStatusPrompt CurrentSceneStatus,
        IAgentSessionTranscriptSink TranscriptSink,
        VisualContextMode VisualContextMode,
        OpenAIChatClientKind ChatClientKind);
}
