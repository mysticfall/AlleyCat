using AlleyCat.Character;
using AlleyCat.Core;
using AlleyCat.IntegrationTests.Support;
using AlleyCat.Mind.AI;
using AlleyCat.Mind.AI.Prompting;
using AlleyCat.Mind.AI.Provider;
using AlleyCat.Mind.AI.SceneStatus;
using AlleyCat.Mind.Attention;
using AlleyCat.Mind.Observation;
using AlleyCat.Scene;
using AlleyCat.TestFramework;
using AlleyCat.Vision;
using Godot;
using Microsoft.Extensions.AI;
using Xunit;
using AgentObservation = AlleyCat.Mind.Observation.Observation;

namespace AlleyCat.IntegrationTests.Mind.AI.Prompting;

/// <summary>
/// Godot-runtime coverage proving the authored shared guidance and the corrected tool metadata actually reach the
/// model together with the context they describe: one captured provider request carries the rendered shared
/// instruction, a new player reply marked newly presented in the event timeline, fresh current-scene status, and
/// the session-tool inventory.
/// </summary>
[Headless]
public sealed partial class SharedGuidanceDeliveryIntegrationTests
{
    private const string CurrentScenePromptPath = "res://assets/characters/prompts/current_scene.tres";

    /// <summary>
    /// A fresh player reply during held generation produces a replacement request whose options carry the rendered
    /// shared instruction and tool metadata, and whose messages lead with the canonical timeline message and
    /// current-scene status.
    /// </summary>
    [Fact]
    public async Task ProviderRequest_CarriesGuidanceNewReplySceneStatusAndCorrectedToolMetadata()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CapturingSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack
            {
                Sections = [new FilePromptSection { FilePath = "res://prompts/mind.md", Name = "Instructions" }],
            },
            CurrentSceneStatus = Assert.IsType<PromptStack>(
                ResourceLoader.Load(CurrentScenePromptPath),
                exactMatch: false),
            ClientProvider = clientProvider,
            // The attended player must survive the whole request cycle without decay-sensitive defaults.
            AttentionDecayPerSecond = 0f,
        };
        mind.AddChild(new AttendedCharacterSceneStatusProjector
        {
            ProjectorID = AttendedCharacterSceneStatusProjector.ProjectorIDValue,
        });
        // The shared current-scene stack also binds the own stance-and-gait projector;
        // this fixture character has no animation catalogue, so its projection is empty and renders no block.
        mind.AddChild(new OwnAnimationSceneStatusProjector());
        // The exact request-shape and inventory expectations below pin the default `tools` visual-context mode, so
        // a developer machine's `AI:VisualContextMode` override cannot reshape this fixture's requests.
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        mind.ReinforceAttentionForTest(player.FullId);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new ObservedSpeech(player.FullId, "I am heading to the market now.", ["char:owner"]));
            await WaitUntilAsync(sceneTree, () => clientProvider.Captures.Count == 2);
            CapturedRequest freshRequest = clientProvider.Captures[1];

            // The replacement request replays the bootstrap, the consolidated synthetic scene-update exchange
            // for the fresh player reply, and the fresh scene-status suffix rendered last.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                freshRequest.Messages.Select(static message => message.Role));
            // No event-history user message or newly-presented marking exists anywhere model-facing.
            Assert.DoesNotContain(
                "<Event History>",
                string.Join('\n', freshRequest.Messages.Select(static message => message.Text)),
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "[new]",
                string.Join('\n', freshRequest.Messages.Select(static message => message.Text)),
                StringComparison.Ordinal);
            // The fresh player reply reaches the model exactly once through the synthetic exchange's tool
            // result.
            FunctionResultContent delivery = Assert.IsType<FunctionResultContent>(
                Assert.Single(freshRequest.Messages[2].Contents));
            Assert.Equal(
                "Heard `char:fixture_player` say to me: I am heading to the market now.",
                ExtractObservedLine(delivery.Result?.ToString()));
            // The delivered line's event time is relative to this request's composition moment: a fresh reply
            // delivered immediately reads "just now", never an absolute game time.
            Assert.Contains("(just now)", delivery.Result?.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("game time)", delivery.Result?.ToString(), StringComparison.Ordinal);

            // Fresh current-scene status renders last on the same request, stating its snapshot's
            // current game time unconditionally — including with an attended character present.
            ChatMessage sceneStatus = freshRequest.Messages[^1];
            Assert.Contains("Current attended characters:", sceneStatus.Text, StringComparison.Ordinal);
            Assert.Contains("char:fixture_player", sceneStatus.Text, StringComparison.Ordinal);
            Assert.Matches(
                new System.Text.RegularExpressions.Regex(@"Current game time: \d+\.\ds"),
                sceneStatus.Text);

            // The authored shared guidance reaches the request fully rendered: non-empty, built from this mind's
            // character context, and free of unresolved template placeholders. Exact prose wording is game content
            // and stays tunable, so only delivery is asserted here.
            Assert.NotEmpty(freshRequest.Instructions);
            Assert.Contains(owner.FullId, freshRequest.Instructions, StringComparison.Ordinal);
            Assert.DoesNotContain("{{", freshRequest.Instructions, StringComparison.Ordinal);

            // The corrected tool metadata reaches the model on the same request. The default `tools` visual-context
            // mode composes the two zero-argument visual tools beside the production inventory.
            Assert.Equal(
                ["capture_view", "minimap", "read_lore", "speak", "wait"],
                [.. freshRequest.Tools.Keys.OrderBy(static name => name, StringComparer.Ordinal)]);
            Assert.Contains("Lore Catalogue", freshRequest.Tools["read_lore"], StringComparison.Ordinal);
            Assert.Contains("not omniscient facts", freshRequest.Tools["read_lore"], StringComparison.Ordinal);
            Assert.Contains("arrive automatically", freshRequest.Tools["wait"], StringComparison.Ordinal);
            Assert.DoesNotContain("nothing new reaches you", freshRequest.Tools["wait"], StringComparison.Ordinal);
            Assert.Contains("never what was observed", freshRequest.Tools["wait"], StringComparison.Ordinal);
        }
        finally
        {
            mind.QueueFree();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// The delivered instruction teaches addressee wording, including neutral entries, and distinguishes an
    /// addressed reply opportunity from overheard context.
    /// </summary>
    [Fact]
    public async Task ProviderRequest_InstructionTeachesSpeechAddresseeInterpretation()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        CapturingSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack
            {
                Sections = [new FilePromptSection { FilePath = "res://prompts/mind.md", Name = "Instructions" }],
            },
            CurrentSceneStatus = Assert.IsType<PromptStack>(
                ResourceLoader.Load(CurrentScenePromptPath),
                exactMatch: false),
            ClientProvider = clientProvider,
        };
        mind.AddChild(new AttendedCharacterSceneStatusProjector
        {
            ProjectorID = AttendedCharacterSceneStatusProjector.ProjectorIDValue,
        });
        // The shared current-scene stack also binds the own stance-and-gait projector;
        // this fixture character has no animation catalogue, so its projection is empty and renders no block.
        mind.AddChild(new OwnAnimationSceneStatusProjector());
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Captures.Count == 1);
            string instructions = clientProvider.Captures[0].Instructions;

            string sceneDelivery = AuthoredSection(instructions, "Scene Delivery");
            Assert.Contains("no addressee claim", sceneDelivery, StringComparison.Ordinal);
            Assert.Contains("infer from context", sceneDelivery, StringComparison.Ordinal);

            string choosingActions = AuthoredSection(instructions, "Choosing Actions");
            Assert.Contains("addressed to you", choosingActions, StringComparison.Ordinal);
            Assert.Contains("reply opportunity", choosingActions, StringComparison.Ordinal);
            Assert.Contains("addressed to other characters", choosingActions, StringComparison.Ordinal);
            Assert.Contains("overheard context", choosingActions, StringComparison.Ordinal);
        }
        finally
        {
            mind.QueueFree();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// The delivered instruction anchors each time correctly: the current scene time describes
    /// the latest request's snapshot, while a retained event's age is relative to the scene update that first
    /// delivered it and is never re-aged — so a retained "just now" is not presented as happening now.
    /// </summary>
    [Fact]
    public async Task ProviderRequest_InstructionAnchorsEventAgesToTheirOwnSceneUpdate()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        CapturingSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack
            {
                Sections = [new FilePromptSection { FilePath = "res://prompts/mind.md", Name = "Instructions" }],
            },
            CurrentSceneStatus = Assert.IsType<PromptStack>(
                ResourceLoader.Load(CurrentScenePromptPath),
                exactMatch: false),
            ClientProvider = clientProvider,
        };
        mind.AddChild(new AttendedCharacterSceneStatusProjector
        {
            ProjectorID = AttendedCharacterSceneStatusProjector.ProjectorIDValue,
        });
        // The shared current-scene stack also binds the own stance-and-gait projector;
        // this fixture character has no animation catalogue, so its projection is empty and renders no block.
        mind.AddChild(new OwnAnimationSceneStatusProjector());
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Captures.Count == 1);
            string time = AuthoredSection(clientProvider.Captures[0].Instructions, "Time");

            // Current scene time: the latest request's snapshot.
            Assert.Contains("the moment the latest request was captured", time, StringComparison.Ordinal);
            // Retained event age: relative to its own scene update, never re-aged, so not current.
            Assert.Contains("relative to the scene update that first delivered it", time, StringComparison.Ordinal);
            Assert.Contains("never updated afterwards", time, StringComparison.Ordinal);
            Assert.Contains("not that it is happening now", time, StringComparison.Ordinal);
        }
        finally
        {
            mind.QueueFree();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>Returns the authored markdown passage from the named top-level heading to the next one.</summary>
    private static string AuthoredSection(string source, string heading)
    {
        string marker = $"# {heading}";
        int start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Expected a '{marker}' heading in the rendered shared instruction.");
        int end = source.IndexOf("\n# ", start + marker.Length, StringComparison.Ordinal);

        return end < 0 ? source[start..] : source[start..end];
    }

    private static async Task WaitUntilAsync(SceneTree sceneTree, Func<bool> predicate, int maxFrames = 300)
    {
        for (int frame = 0; frame < maxFrames && !predicate(); frame++)
        {
            await TestUtils.WaitForNextFrameAsync(sceneTree);
        }

        Assert.True(predicate(), $"Condition was not met within {maxFrames} frames.");
    }

    private sealed class TestCharacter : ICharacter
    {
        public string Id { get; set; } = "owner";

        public string FullId => $"char:{Id}";

        public IReadOnlyList<IComponent> Components { get; } = [];

        public IReadOnlyList<VisualCue> VisualCues { get; } = [];

        public Transform3D GlobalTransform { get; set; } = Transform3D.Identity;
    }

    private sealed partial class TestAgenticMind(ICharacter owner) : AgenticMind
    {
        public void ObserveForTest(AgentObservation observation) => Observe(observation);

        public void ReinforceAttentionForTest(string fullId)
            => ReinforceAttention(fullId, 1f, AttentionSettings.Create(1f, 0f, 0.05f, 0.25f));

        protected override ICharacter ResolveOwningCharacter() => owner;
    }

    /// <summary>Immutable snapshot of one provider request: messages plus the model-facing options fields.</summary>
    private sealed record CapturedRequest(
        IReadOnlyList<ChatMessage> Messages,
        string Instructions,
        IReadOnlyDictionary<string, string> Tools);

    private sealed partial class CapturingSessionClientProvider : ClientProvider
    {
        private readonly Queue<Func<CancellationToken, Task<ChatResponse>>> _steps = new();

        public List<CapturedRequest> Captures { get; } = [];

        public void EnqueueHold(TaskCompletionSource started) => EnqueueHoldStep(started);

        public void EnqueueHoldForever() => EnqueueHoldStep(null);

        public override IChatClient CreateChatClient(string subjectFullId) => new CapturingClient(this);

        private void EnqueueHoldStep(TaskCompletionSource? started)
        {
            _steps.Enqueue(async cancellationToken =>
            {
                _ = (started?.TrySetResult());
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new ChatResponse();
            });
        }

        private sealed class CapturingClient(CapturingSessionClientProvider owner) : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                owner.Captures.Add(new CapturedRequest(
                    [.. messages],
                    options?.Instructions ?? string.Empty,
                    options?.Tools?.OfType<AIFunction>().ToDictionary(
                        static function => function.Name,
                        static function => function.Description ?? string.Empty)
                    ?? []));
                cancellationToken.ThrowIfCancellationRequested();
                return owner._steps.Count == 0
                    ? throw new InvalidOperationException(
                        "The capturing session client received an unexpected request.")
                    : owner._steps.Dequeue()(cancellationToken);
            }

            public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
                foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
                {
                    yield return update;
                }
            }

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }

    /// <summary>
    /// Extracts the player-reply line from the synthetic delivery's tool-result text: canonical
    /// observation lines carry a trailing game-time suffix.
    /// </summary>
    private static string ExtractObservedLine(string? delivered)
    {
        Assert.NotNull(delivered);
        string line = delivered!.Split('\n').Single(
            static line => line.Contains("char:fixture_player", StringComparison.Ordinal));
        // Canonical lines keep their relative observation-age suffix (for example " (just now)"); strip it for
        // the wording comparison.
        int suffix = line.LastIndexOf(" (", StringComparison.Ordinal);
        return suffix > 0 && line.EndsWith(')') ? line[..suffix] : line;
    }
}
