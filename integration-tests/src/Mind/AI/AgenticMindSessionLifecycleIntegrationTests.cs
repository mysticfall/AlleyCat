using System.Text;
using System.Text.Json;
using AlleyCat.Character;
using AlleyCat.Core;
using AlleyCat.IntegrationTests.Mind.AI.Decision;
using AlleyCat.IntegrationTests.Support;
using AlleyCat.Mind.AI;
using AlleyCat.Mind.AI.Decision;
using AlleyCat.Mind.AI.Prompting;
using AlleyCat.Mind.AI.Provider;
using AlleyCat.Mind.AI.Tool;
using AlleyCat.Mind.Attention;
using AlleyCat.Mind.Observation;
using AlleyCat.Mind.Perception;
using AlleyCat.Scene;
using AlleyCat.Speech;
using AlleyCat.Speech.Generation;
using AlleyCat.Speech.LipSync;
using AlleyCat.Speech.Voice;
using AlleyCat.TestFramework;
using AlleyCat.Vision;
using Godot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using AgentObservation = AlleyCat.Mind.Observation.Observation;

namespace AlleyCat.IntegrationTests.Mind.AI;

/// <summary>
/// Godot-runtime coverage for the AgenticMind session lifecycle: fire-and-forget start with containment, the
/// urgency-aware scheduling bridge — ordinary pressure versus fresh-turn invalidation, and
/// wait-owned fresh delivery through the wait's natural result — and node-exit cancellation of generation and tool
/// work.
/// </summary>
[Headless]
public sealed partial class AgenticMindSessionLifecycleIntegrationTests
{
    /// <summary>
    /// Missing session configuration is contained: the failure is logged once, the session never issues a
    /// request, and it stays ended for the node's remaining lifetime.
    /// </summary>
    [Fact]
    public async Task SessionFailure_WithMissingConfiguration_IsContainedLoggedOnceAndStaysEnded()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        TestAgenticMind mind = new(owner)
        {
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await WaitUntilAsync(
                sceneTree,
                () => loggerProvider.Entries.Any(entry =>
                    entry.Level == LogLevel.Error
                    && entry.Exception is InvalidOperationException
                    && entry.Exception.Message.Contains("SystemInstruction prompt stack", StringComparison.Ordinal)));
            mind.ObserveForTest(new TestObservation(1f, "after-failure"));
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            _ = Assert.Single(loggerProvider.Entries, entry =>
                    entry.Level == LogLevel.Error
                    && entry.Exception is InvalidOperationException);
            Assert.Empty(clientProvider.Requests);
            Assert.Empty(mind.GetLatestRenderContext());
            Assert.Equal(["after-failure"], TimelineValues(mind));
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
    /// An ordinary notable signal during held generation never cancels the request. The next natural request
    /// delivers it through a runtime-authored scene-update exchange, with no scheduling payload.
    /// </summary>
    [Fact]
    public async Task NotableSignal_DuringGeneration_CompletesGenerationAndRendersAtNextContextBoundary()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CapturingTool tool = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldUntilReleasedCall(firstRequestStarted, releaseGeneration, "capture_context");
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
            Tools = [tool],
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new TestObservation(1f, "bridge"));
            await TestUtils.WaitForFramesAsync(sceneTree, 4);

            // No cancellation and no separate delivery request: the held generation is still the only request.
            _ = Assert.Single(clientProvider.Requests);
            _ = releaseGeneration.TrySetResult();

            await WaitUntilAsync(sceneTree, () => tool.CapturedContexts.Count == 1);
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            IReadOnlyList<ChatMessage> nextRequest = clientProvider.Requests[1];
            // The naturally-next request replays the retained capture exchange between the bootstrap input and
            // one runtime-authored scene-update exchange that delivers the mid-generation event, with the fresh
            // current-scene status rendered last. Scheduling contributed no observation payload.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                nextRequest.Select(message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, nextRequest[0].Text);
            Assert.Equal(1, GetSceneUpdateExchangeCount(nextRequest));
            string delivered = GetDeliveredSceneUpdates(nextRequest);
            Assert.Contains("- bridge", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("[new]", delivered, StringComparison.Ordinal);

            // Node exit ends the held second request quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);

            Assert.Equal(2, clientProvider.Requests.Count);
            Assert.Equal(["bridge"], TimelineValues(mind));
        }
        finally
        {
            mind.Free();
            tool.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// Non-self observed speech during held generation requires a fresh turn immediately. Its replacement request
    /// delivers the speech only through the runtime-authored scene-update exchange.
    /// </summary>
    [Fact]
    public async Task ExternalSpeech_DuringGeneration_InvalidatesStaleGenerationImmediately()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new ObservedSpeech("char:someone-else", "You there?", ["char:owner"]));

            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            IReadOnlyList<ChatMessage> freshRequest = clientProvider.Requests[1];
            // The fresh replacement request replays the bootstrap, delivers the speech through one
            // runtime-authored scene-update exchange, and renders the fresh current-scene status last. It contains
            // no scheduling payload.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                freshRequest.Select(message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, freshRequest[0].Text);
            string delivered = GetDeliveredSceneUpdates(freshRequest);
            Assert.Contains("Heard `char:someone-else` say to me: You there?", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("[new]", delivered, StringComparison.Ordinal);

            // Node exit ends the held replacement request quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
        }
        finally
        {
            mind.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// A textless continued-segment resume crosses the real Voice-to-Mind subscription boundary, cancels the
    /// stale request, and holds the replacement until its own grouped completion has been perceived. Unrelated
    /// group/index settlements and published settlement never release the lease.
    /// </summary>
    [Fact]
    public async Task GroupedContinuation_ResumeCancelsAndHoldsUntilMatchingJoinedCompletion()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        List<SpeechPercept> percepts = [];
        hearing.Perceived += percept => percepts.Add(Assert.IsType<SpeechPercept>(percept));
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("continued", 1));

            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(percepts);
            Assert.Empty(mind.GetTimelineForTest());

            // Other-group, other-index, and Published are all non-matching lifecycle traffic. They must not
            // release the active continued segment before text has completed.
            source.EmitSpeechResumed(new SpeechSegmentMetadata("other", 1));
            source.EmitSpeechSettlement(new SpeechSegmentMetadata("other", 1), SpeechSegmentSettlementKind.Blank);
            source.EmitSpeechSettlement(new SpeechSegmentMetadata("continued", 2), SpeechSegmentSettlementKind.Failed);
            source.EmitSpeechSettlement(new SpeechSegmentMetadata("continued", 1), SpeechSegmentSettlementKind.Published);
            source.PublishCompletedSpeech("late prefix", new SpeechSegmentMetadata("continued", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);

            source.PublishCompletedSpeech("continued text", new SpeechSegmentMetadata("continued", 1), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: late prefix … continued text", delivered, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(delivered, "late prefix … continued text"));
            Assert.Equal(
                ["late prefix", "continued text"],
                mind.GetTimelineForTest().OfType<ObservedSpeech>().Select(speech => speech.Content));
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A textless onset cue crosses the real Voice-to-Mind subscription boundary, cancels the stale request, and
    /// holds the replacement until its own grouped completion has been perceived. Unrelated group settlements and
    /// the published settlement never release the lease.
    /// </summary>
    [Fact]
    public async Task StartedContinuation_OnsetCancelsAndHoldsUntilMatchingJoinedCompletion()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        List<SpeechPercept> percepts = [];
        hearing.Perceived += percept => percepts.Add(Assert.IsType<SpeechPercept>(percept));
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));

            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(percepts);
            Assert.Empty(mind.GetTimelineForTest());

            // Other-group traffic and the published settlement are non-matching: they must not release the pending
            // onset before text has completed.
            source.EmitSpeechSettlement(new SpeechSegmentMetadata("other-group", 0), SpeechSegmentSettlementKind.Blank);
            source.EmitSpeechSettlement(new SpeechSegmentMetadata("onset-group", 0), SpeechSegmentSettlementKind.Published);
            await mind.DrainPerceptionsForTestAsync();
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);

            source.PublishCompletedSpeech("onset text", new SpeechSegmentMetadata("onset-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: onset text", delivered, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(delivered, "Heard `char:speaker` say to me: onset text"));
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A duplicate onset cue for the same identity is idempotent: no second lease is stacked, so a single blank
    /// settlement releases the hold and the replacement request proceeds.
    /// </summary>
    [Fact]
    public async Task StartedContinuation_DuplicateOnsetCueIsIdempotent()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);

            // One blank settlement releases every lease the two identical cues created: a stacked second lease
            // would keep the replacement request held behind the rendering barrier.
            source.EmitSpeechSettlement(new SpeechSegmentMetadata("onset-group", 0), SpeechSegmentSettlementKind.Blank);
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);
            Assert.Equal(
                [ChatRole.User, ChatRole.User],
                clientProvider.Requests[1].Select(message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, clientProvider.Requests[1][0].Text);
            // No speech committed, so no synthetic scene-update exchange exists.
            Assert.Equal(0, GetSceneUpdateExchangeCount(clientProvider.Requests[1]));
            Assert.Empty(mind.GetTimelineForTest());
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A manual synthetic token's hold completes when the source voice's ungrouped speech observation is delivered:
    /// the replacement request carries the rendered speech exactly once while the public observation stays
    /// ungrouped.
    /// </summary>
    [Fact]
    public async Task StartedContinuation_ManualSyntheticToken_CompletesThroughUngroupedSpeechDelivery()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechStarted(new SpeechSegmentMetadata("synthetic-manual-token", 0));
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(mind.GetTimelineForTest());

            // Manual completed speech publishes ungrouped: no segment metadata reaches hearing or the timeline.
            source.PublishCompletedSpeech("manual speech", declaredRecipients: [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            string deliveredText = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: manual speech", deliveredText, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(deliveredText, "Heard `char:speaker` say to me: manual speech"));

            ObservedSpeech ungrouped = Assert.IsType<ObservedSpeech>(Assert.Single(mind.GetTimelineForTest()));
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A start cue that arrives after its group's completed speech already committed and its delivery was consumed
    /// cannot settle through delivery: the settled-hold watchdog releases the lease textlessly on the cue's own
    /// sweep, so the runner issues its next model request with no further settlement cue and without duplicating
    /// the already-delivered speech (liveness).
    /// </summary>
    [Fact]
    public async Task StartedContinuation_CueAfterSpeechAlreadyDelivered_WatchdogReleasesHoldTextlessly()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Completed grouped speech commits while the first generation is held: the fresh delivery cancels the
            // held request, the replacement request consumes the deliverable window, and the record settles into
            // the timeline — all before any cue exists (the reverse of production's cue-first ordering).
            source.PublishCompletedSpeech("late text", new SpeechSegmentMetadata("late-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);
            await WaitUntilAsync(sceneTree, () => mind.GetTimelineForTest().Count == 1);

            IReadOnlyList<ChatMessage> deliveredRequest = clientProvider.Requests[1];
            Assert.Contains(
                "Heard `char:speaker` say to me: late text",
                GetDeliveredSceneUpdates(deliveredRequest),
                StringComparison.Ordinal);
            ObservedSpeech committed = Assert.IsType<ObservedSpeech>(Assert.Single(mind.GetTimelineForTest()));
            Assert.Equal("late text", committed.Content);

            // The onset cue now arrives for speech that already committed and left the deliverable window. No
            // settlement and no further completed speech follows: only the watchdog's sweep can release the hold.
            source.EmitSpeechStarted(new SpeechSegmentMetadata("late-group", 0));
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 3);

            // The next model request replays the retained synthetic exchange exactly once — the watchdog released
            // the hold textlessly with no fabricated duplicate for the group.
            IReadOnlyList<ChatMessage> swept = clientProvider.Requests[2];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                swept.Select(message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, swept[0].Text);
            Assert.Equal(1, GetSceneUpdateExchangeCount(swept));
            Assert.Equal(1, CountOccurrences(GetDeliveredSceneUpdates(swept), "Heard `char:speaker` say to me: late text"));
            _ = Assert.Single(mind.GetTimelineForTest());
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A cue from a speaker the Mind does not attend registers nothing and cancels nothing: generation and the
    /// tool batch continue through the cue, no hold appears, and the speaker's completed
    /// speech still arrives later as an ordinary all-hearer fresh turn.
    /// </summary>
    [Fact]
    public async Task StartedContinuation_FromUnattendedSpeaker_RegistersNothingAndCancelsNothing()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldUntilReleasedCallBatch(
            firstRequestStarted,
            releaseGeneration,
            new FunctionCallContent("after-call", "speak", new Dictionary<string, object?> { ["speech"] = "After" }));
        clientProvider.EnqueueHoldForever();
        // No attention reinforcement: the speaker stays outside this Mind's attention snapshot, so its cues are
        // never forwarded.
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, speaker, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);

        // The session's automatic post-speech park resolves immediately through the scripted always-act
        // wait client, so this fact's consecutive-turn flow stays as fast as before parking existed.
        mind.SetSceneDecisionClientForTesting(new ScriptedWaitDecisionClient(WaitVerdict.ActNow));
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        mind.AddChild(new SpeechPerception());
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("unattended-group", 1));
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            // The cue suppressed nothing: the request still holds without cancellation, no hold exists, and the
            // delivery window stays empty.
            Assert.False(clientProvider.EndedByCancellation());
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(mind.GetTimelineForTest());

            // Generation and its tool batch complete normally through the cue.
            _ = releaseGeneration.TrySetResult();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);
            Assert.False(clientProvider.EndedByCancellation());

            // The unattended speaker's completed speech is ordinary all-hearer freshness: it invalidates the
            // following held request and delivers one joined replacement turn.
            source.PublishCompletedSpeech("unattended words", new SpeechSegmentMetadata("unattended-group", 1), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 3);

            Assert.Contains(
                "Heard `char:speaker` say to me: unattended words",
                GetDeliveredSceneUpdates(clientProvider.Requests[2]),
                StringComparison.Ordinal);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A shared speaker onset is conversation-scoped, never room-wide: of three Minds hearing the same source
    /// voice, only the two attending the speaker cancel their in-flight request and hold their replacement
    /// behind their own cue lease — each independently, on its own session — while the unattended Mind's
    /// generation and tool batch continue through the cue, and the speaker's later completed speech still
    /// reaches all three Minds as ordinary fresh observations.
    /// </summary>
    [Fact]
    public async Task SharedSpeakerOnset_SuppressesAttendedMindsIndependentlyWhileUnattendedMindContinues()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearingA = new();
        Hearing hearingB = new();
        Hearing hearingC = new();
        TestVoice ownerVoiceA = new()
        {
            Id = "voice-a",
        };
        TestVoice ownerVoiceB = new()
        {
            Id = "voice-b",
        };
        TestVoice ownerVoiceC = new()
        {
            Id = "voice-c",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter ownerA = new(hearingA, ownerVoiceA)
        {
            Id = "npc_a",
        };
        TestCharacter ownerB = new(hearingB, ownerVoiceB)
        {
            Id = "npc_b",
        };
        TestCharacter ownerC = new(hearingC, ownerVoiceC)
        {
            Id = "npc_c",
        };
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        CapturingTool continuingTool = new();
        TaskCompletionSource requestAStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource requestBStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource requestCStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseUnattendedGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProviderA = new();
        clientProviderA.EnqueueHold(requestAStarted);
        clientProviderA.EnqueueHoldForever();
        ScriptedSessionClientProvider clientProviderB = new();
        clientProviderB.EnqueueHold(requestBStarted);
        clientProviderB.EnqueueHoldForever();
        ScriptedSessionClientProvider clientProviderC = new();
        clientProviderC.EnqueueHoldUntilReleasedCallBatch(
            requestCStarted,
            releaseUnattendedGeneration,
            new FunctionCallContent("after-cue-call", "capture_context", new Dictionary<string, object?>()));
        clientProviderC.EnqueueHoldForever();
        TestAgenticMind attendedMindA = CreateVoiceRoutedMind(ownerA, speaker, player, clientProviderA);
        TestAgenticMind attendedMindB = CreateVoiceRoutedMind(ownerB, speaker, player, clientProviderB);
        // No attention reinforcement for the third Mind: the speaker stays outside its attention snapshot, so
        // the shared cue is never forwarded to it.
        TestAgenticMind unattendedMindC = CreateVoiceRoutedMind(
            ownerC,
            speaker,
            player,
            clientProviderC,
            extraSceneMember: null,
            attendSpeaker: false,
            tools: [continuingTool]);
        List<SpeechPercept> perceptsA = [];
        List<SpeechPercept> perceptsB = [];
        List<SpeechPercept> perceptsC = [];
        hearingA.Perceived += percept => perceptsA.Add(Assert.IsType<SpeechPercept>(percept));
        hearingB.Perceived += percept => perceptsB.Add(Assert.IsType<SpeechPercept>(percept));
        hearingC.Perceived += percept => perceptsC.Add(Assert.IsType<SpeechPercept>(percept));
        Node root = AddSharedVoiceRoute(
            sceneTree,
            source,
            (hearingA, ownerVoiceA, attendedMindA),
            (hearingB, ownerVoiceB, attendedMindB),
            (hearingC, ownerVoiceC, unattendedMindC));

        try
        {
            await requestAStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await requestBStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await requestCStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // One onset cue with a real group id reaches every subscribed Mind through the same source voice.
            source.EmitSpeechStarted(new SpeechSegmentMetadata("shared-group", 0));

            // Each attended Mind suppressed independently: its own session cancelled its own request, and its
            // own hold keeps the replacement request from issuing while the hold is pending.
            await WaitUntilAsync(sceneTree, clientProviderA.EndedByCancellation);
            await WaitUntilAsync(sceneTree, clientProviderB.EndedByCancellation);
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProviderA.Requests);
            _ = Assert.Single(clientProviderB.Requests);
            Assert.Empty(attendedMindA.GetTimelineForTest());
            Assert.Empty(attendedMindB.GetTimelineForTest());
            Assert.Empty(perceptsA);
            Assert.Empty(perceptsB);

            // The unattended Mind's work is untouched by the cue: no cancellation, no hold, and its held
            // generation plus tool batch run to completion once released.
            Assert.False(clientProviderC.EndedByCancellation());
            _ = Assert.Single(clientProviderC.Requests);
            _ = releaseUnattendedGeneration.TrySetResult();
            await WaitUntilAsync(sceneTree, () => clientProviderC.Requests.Count == 2);
            Assert.False(clientProviderC.EndedByCancellation());
            _ = Assert.Single(continuingTool.CapturedContexts);
            Assert.Empty(unattendedMindC.GetTimelineForTest());
            Assert.Empty(perceptsC);

            // Completed speech is attention-independent all-hearer freshness: every Mind — attended or not —
            // receives the same speech and turns it into one fresh replacement observation.
            source.PublishCompletedSpeech("shared room words", new SpeechSegmentMetadata("shared-group", 0), [ownerA.FullId, ownerB.FullId, ownerC.FullId]);
            await attendedMindA.DrainPerceptionsForTestAsync();
            await attendedMindB.DrainPerceptionsForTestAsync();
            await unattendedMindC.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProviderA.Requests.Count == 2);
            await WaitUntilAsync(sceneTree, () => clientProviderB.Requests.Count == 2);
            await WaitUntilAsync(sceneTree, () => clientProviderC.Requests.Count == 3);

            (ScriptedSessionClientProvider ClientProvider, int ReplacementIndex)[] replacements =
                [(clientProviderA, 1), (clientProviderB, 1), (clientProviderC, 2)];
            foreach ((ScriptedSessionClientProvider clientProvider, int replacementIndex) in replacements)
            {
                IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[replacementIndex];
                Assert.Equal(1, GetSceneUpdateExchangeCount(replacement));
                string delivered = GetDeliveredSceneUpdates(replacement);
                Assert.Contains("Heard `char:speaker` say to me: shared room words", delivered, StringComparison.Ordinal);
                Assert.Equal(1, CountOccurrences(delivered, "Heard `char:speaker` say to me: shared room words"));
            }

            (TestAgenticMind Mind, IReadOnlyList<SpeechPercept> Percepts)[] hearers =
                [(attendedMindA, perceptsA), (attendedMindB, perceptsB), (unattendedMindC, perceptsC)];
            foreach ((TestAgenticMind mind, IReadOnlyList<SpeechPercept> percepts) in hearers)
            {
                ObservedSpeech observed = Assert.IsType<ObservedSpeech>(
                    Assert.Single(mind.GetTimelineForTest()));
                Assert.Equal(speaker.FullId, observed.ActorId);
                Assert.Equal("shared room words", observed.Content);
                SpeechPercept percept = Assert.Single(percepts);
                Assert.Equal("shared room words", percept.Content);
            }
        }
        finally
        {
            root.QueueFree();
            continuingTool.Free();
            clientProviderA.Free();
            clientProviderB.Free();
            clientProviderC.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// An attended onset that wins before speak admission refuses it with zero side effects: no TTS request, no
    /// queue item, no hearing event, and no self-observation exist, and the refused batch — whose assistant call
    /// received the non-throwing not-delivered result before settlement — stays retained, while the replacement
    /// request waits behind the cue's hold until the player's completed speech settles it.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_CueFirst_RefusesAdmissionWithZeroSideEffects()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        SessionSpeechGenerator speechGenerator = new()
        {
            NextResult = CreateWaveFileBytes([0x34, 0x12], 16000),
        };
        StubSessionLipSyncPlayer lipSyncPlayer = new();
        SessionAIVoice ownerAiVoice = new()
        {
            Id = "owner-voice",
            SpeechGenerator = speechGenerator,
            LipSyncPlayer = lipSyncPlayer,
        };
        TestCharacter owner = new(hearing, ownerAiVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSpeakCall = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldUntilReleasedCallBatch(
            firstRequestStarted,
            releaseSpeakCall,
            new FunctionCallContent("speak-call", "speak", new Dictionary<string, object?> { ["speech"] = "Hi there" }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        List<SpeechPercept> percepts = [];
        hearing.Perceived += percept => percepts.Add(Assert.IsType<SpeechPercept>(percept));
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind, speechGenerator, lipSyncPlayer, ownerAiVoice);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // The attended speaker's window opens before the speak call is released, so the submission blocks in
            // the turn-taking guard — selected but never admitted.
            source.BeginSpeechWindow();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
            _ = releaseSpeakCall.TrySetResult();
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            Assert.Equal(0, speechGenerator.GenerateCallCount);
            Assert.Equal(0, ownerAiVoice.HandOffCount);
            Assert.False(ownerAiVoice.IsSpeaking);
            Assert.Empty(percepts);
            Assert.Empty(mind.GetTimelineForTest());
            _ = Assert.Single(clientProvider.Requests);

            source.PublishCompletedSpeech("player words", new SpeechSegmentMetadata("onset-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            Assert.Equal(0, speechGenerator.GenerateCallCount);
            Assert.Equal(0, ownerAiVoice.HandOffCount);
            // The refused speak batch stays retained — its assistant call and not-delivered result replay in the
            // replacement — while the refused speech left no timeline entry and never arrives as a scene update.
            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            // The speech never reached playback hand-off, so it committed no action and the batch never parked.
            Assert.DoesNotContain(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                static call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            Assert.Contains(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                call => call.CallId == "speak-call");
            Assert.Contains(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => result.CallId == "speak-call");
            Assert.DoesNotContain(
                mind.GetTimelineForTest(),
                observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId);
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: player words", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("I said:", delivered, StringComparison.Ordinal);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A submission admitted before the attended onset is protected for its whole pipeline life: the cue's hold
    /// never cancels the in-flight TTS, playback hand-off commits exactly one self-observation, and the next model
    /// request stays blocked until the player's completed speech settles the hold. The
    /// settled speak exchange stays retained, and the committed self-speech never arrives as a scene update.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_AdmissionFirst_ProtectedSpeakSettlesNaturallyAndHoldsNextRequest()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TaskCompletionSource<byte[]> generationHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SessionSpeechGenerator speechGenerator = new()
        {
            PendingResult = generationHeld,
        };
        StubSessionLipSyncPlayer lipSyncPlayer = new();
        SessionAIVoice ownerAiVoice = new()
        {
            Id = "owner-voice",
            SpeechGenerator = speechGenerator,
            LipSyncPlayer = lipSyncPlayer,
        };
        TestCharacter owner = new(hearing, ownerAiVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-call", "speak", new Dictionary<string, object?> { ["speech"] = "Greetings" }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        List<SpeechPercept> percepts = [];
        hearing.Perceived += percept => percepts.Add(Assert.IsType<SpeechPercept>(percept));
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind, speechGenerator, lipSyncPlayer, ownerAiVoice);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 1);
            // Admission commits — the TTS request exists — while its generation stays held.
            await WaitUntilAsync(sceneTree, () => speechGenerator.GenerateCallCount == 1);
            Assert.True(ownerAiVoice.IsSpeaking, "Admission opens the speaking window before generation.");

            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            await TestUtils.WaitForFramesAsync(sceneTree, 4);

            // The protected pipeline continues past the cue: releasing generation completes conversion,
            // preparation, and playback hand-off, committing exactly one self-observation.
            _ = generationHeld.TrySetResult(CreateWaveFileBytes([0x34, 0x12], 16000));
            await WaitUntilAsync(sceneTree, () => ownerAiVoice.HandOffCount == 1);
            await WaitUntilAsync(sceneTree, () => mind.GetTimelineForTest().Any(
                observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId));
            ObservedSpeech selfSpeech = Assert.IsType<ObservedSpeech>(
                Assert.Single(
                    mind.GetTimelineForTest(),
                    observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId));
            Assert.Equal("Greetings", selfSpeech.Content);
            Assert.Equal(1, speechGenerator.GenerateCallCount);

            // The cue's hold keeps the next model request blocked even after the speak settled naturally.
            await TestUtils.WaitForFramesAsync(sceneTree, 6);
            _ = Assert.Single(clientProvider.Requests);

            source.PublishCompletedSpeech("player words", new SpeechSegmentMetadata("onset-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            // The settled speak exchange stays retained — the committed speech reaches the model through its own
            // speak call rather than a scene update — alongside the synthetic exchange for the
            // player's words.
            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            FunctionCallContent retainedSpeak = Assert.Single(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                call => call.CallId == "speak-call");
            Assert.Equal("Greetings", retainedSpeak.Arguments!["speech"]?.ToString());
            FunctionResultContent spokenResult = Assert.Single(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => result.CallId == "speak-call");
            Assert.Equal("Spoken through the configured voice.", spokenResult.Result?.ToString());
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: player words", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("I said: Greetings", delivered, StringComparison.Ordinal);
            _ = Assert.Single(percepts, percept => percept.Content == "player words");
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// An unrelated speaker's completed speech — fresh content carrying none of the protected speak's speech
    /// keys — withdraws the admitted submission before playback hand-off: no self-observation exists, the
    /// withdrawn speak batch stays retained with its not-delivered result, and the cueing player's own
    /// completion still settles the surviving hold.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_UnrelatedCompletedSpeech_CancelsTheProtectedAdmittedSpeak()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestVoice unrelated = new()
        {
            Id = "unrelated-voice",
        };
        TaskCompletionSource<byte[]> generationHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SessionSpeechGenerator speechGenerator = new()
        {
            PendingResult = generationHeld,
        };
        StubSessionLipSyncPlayer lipSyncPlayer = new();
        SessionAIVoice ownerAiVoice = new()
        {
            Id = "owner-voice",
            SpeechGenerator = speechGenerator,
            LipSyncPlayer = lipSyncPlayer,
        };
        TestCharacter owner = new(hearing, ownerAiVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        TestCharacter unrelatedSpeaker = new(unrelated)
        {
            Id = "unrelated",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-call", "speak", new Dictionary<string, object?> { ["speech"] = "Greetings" }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider, unrelatedSpeaker);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind, speechGenerator, lipSyncPlayer, ownerAiVoice, unrelated);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 1);
            await WaitUntilAsync(sceneTree, () => speechGenerator.GenerateCallCount == 1);

            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            await TestUtils.WaitForFramesAsync(sceneTree, 4);

            // The unrelated speaker's completed speech is ordinary all-hearer freshness: with no speech key of the
            // protected turn, it withdraws the unhand-offed submission silently.
            unrelated.PublishCompletedSpeech("unrelated chatter", declaredRecipients: [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => mind.GetTimelineForTest().Any(
                observation => observation is ObservedSpeech speech && speech.Content == "unrelated chatter"));
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            Assert.Equal(0, ownerAiVoice.HandOffCount);
            Assert.DoesNotContain(
                mind.GetTimelineForTest(),
                observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId);

            // The surviving cue hold still gates the replacement until the cueing speaker completes.
            _ = Assert.Single(clientProvider.Requests);
            source.PublishCompletedSpeech("player words", new SpeechSegmentMetadata("onset-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            // The withdrawn speak batch settled with its not-delivered result and stays retained, while the
            // synthetic exchange delivers both completed speeches.
            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            // The speech never reached playback hand-off, so it committed no action and the batch never parked.
            Assert.DoesNotContain(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                static call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            Assert.Contains(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => result.CallId == "speak-call");
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: player words", delivered, StringComparison.Ordinal);
            Assert.Contains("Heard `char:unrelated` say to me: unrelated chatter", delivered, StringComparison.Ordinal);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A voice without the admission capability is never refused at a cue and is not arbitration-protected:
    /// the ordinary cancellable submission starts even though an attended onset cue is pending,
    /// the cue's invalidation then withdraws the pre-hand-off submission silently — no hearing event, no
    /// self-observation — and the withdrawn speak batch stays retained once the cueing speech settles.
    /// </summary>
    [Fact]
    public async Task OrdinaryVoiceFallback_CueAfterSubmission_StartsAnywayThenWithdrawsPreHandOffSilently()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        ControllableFallbackVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-call", "speak", new Dictionary<string, object?> { ["speech"] = "Greetings" }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        List<SpeechPercept> percepts = [];
        hearing.Perceived += percept => percepts.Add(Assert.IsType<SpeechPercept>(percept));
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 1);
            await ownerVoice.SubmissionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // The submission was never refused: an ordinary voice's speech starts through the ordinary path
            // regardless of pending arbitration state.
            Assert.Equal(["Greetings"], ownerVoice.Submissions);

            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            await WaitUntilAsync(sceneTree, () => ownerVoice.CancellationObserved);

            // Not arbitration-protected: the cue's invalidation cancels the pre-hand-off submission with the
            // ordinary silent-cancellation semantics — no self-observation exists.
            Assert.True(ownerVoice.CancellationObserved, "The cue must withdraw the unhand-offed ordinary submission.");
            Assert.DoesNotContain(
                mind.GetTimelineForTest(),
                observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId);
            _ = Assert.Single(clientProvider.Requests);

            source.PublishCompletedSpeech("player words", new SpeechSegmentMetadata("onset-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            // The withdrawn speak batch settled with its not-delivered result and stays retained, while the
            // synthetic exchange delivers the cueing player's completion.
            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[1];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            // The speech never reached playback hand-off, so it committed no action and the batch never parked.
            Assert.DoesNotContain(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                static call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            Assert.Contains(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => result.CallId == "speak-call");
            Assert.Contains(
                "Heard `char:speaker` say to me: player words",
                GetDeliveredSceneUpdates(replacement),
                StringComparison.Ordinal);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A voice without the admission capability keeps its post-hand-off speech committed: a cue
    /// arriving after playback hand-off neither cuts the audible speech nor retracts its exactly-once
    /// self-observation, the settled speak exchange stays retained, and the committed self-speech never
    /// arrives as a scene update.
    /// </summary>
    [Fact]
    public async Task OrdinaryVoiceFallback_CueAfterHandOff_KeepsCommittedSpeechAndSelfObservation()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        ControllableFallbackVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-call", "speak", new Dictionary<string, object?> { ["speech"] = "Committed" }));
        clientProvider.EnqueueHoldForever();
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 1);
            await ownerVoice.SubmissionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Playback hand-off commits the ordinary submission irreversibly: the speaking window stays open and
            // exactly one self-observation commits.
            ownerVoice.CompleteHandOff();
            await WaitUntilAsync(sceneTree, () => mind.GetTimelineForTest().Any(
                observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId));
            ObservedSpeech selfSpeech = Assert.IsType<ObservedSpeech>(
                Assert.Single(
                    mind.GetTimelineForTest(),
                    observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId));
            Assert.Equal("Committed", selfSpeech.Content);
            Assert.True(ownerVoice.IsSpeaking, "Committed ordinary speech must never be cut by the later cue.");

            source.EmitSpeechStarted(new SpeechSegmentMetadata("onset-group", 0));
            source.PublishCompletedSpeech("player words", new SpeechSegmentMetadata("onset-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(
                sceneTree,
                () => clientProvider.Requests.Any(request =>
                    GetDeliveredSceneUpdates(request).Contains("player words", StringComparison.Ordinal)));

            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[^1];
            // The settled speak exchange stays retained, and the committed self-speech never arrives as a scene
            // update — it reaches the model through its own retained speak call.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            Assert.True(ownerVoice.IsSpeaking, "The committed audible speech stays uncut after the cue settles.");
            FunctionCallContent retainedSpeak = Assert.Single(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                call => call.CallId == "speak-call");
            Assert.Equal("Committed", retainedSpeak.Arguments!["speech"]?.ToString());
            FunctionResultContent spokenResult = Assert.Single(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => result.CallId == "speak-call");
            Assert.Equal("Spoken through the configured voice.", spokenResult.Result?.ToString());
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Contains("Heard `char:speaker` say to me: player words", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("I said: Committed", delivered, StringComparison.Ordinal);
            ObservedSpeech retained = Assert.IsType<ObservedSpeech>(
                Assert.Single(
                    mind.GetTimelineForTest(),
                    observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId));
            Assert.Equal("Committed", retained.Content);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// After the NPC's committed first speech on an empty prior timeline, the self-speech never arrives as a
    /// scene update: the next request retains the settled speak exchange, delivers only the fresh ordinary
    /// observation through one runtime-authored scene-update exchange, and renders no model-facing
    /// <c>I said:</c> line. Verifies the deterministic request shape only, not model
    /// behaviour.
    /// </summary>
    [Fact]
    public async Task CommittedFirstSpeech_EmptyPriorTimeline_NeverArrivesAsSceneUpdate()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        ControllableFallbackVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-call", "speak", new Dictionary<string, object?> { ["speech"] = "Committed" }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 1);
            await ownerVoice.SubmissionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Playback hand-off commits the NPC's first speech — the only speech on an empty prior timeline.
            ownerVoice.CompleteHandOff();
            await WaitUntilAsync(sceneTree, () => mind.GetTimelineForTest().Any(
                observation => observation is ObservedSpeech speech && speech.ActorId == owner.FullId));

            // A fresh-turn observation requests the next turn; it contributes no second speech entry.
            mind.ObserveForTest(new TestObservation(1f, "a door creaked", Fresh: true));
            await WaitUntilAsync(
                sceneTree,
                () => clientProvider.Requests.Any(request =>
                    GetDeliveredSceneUpdates(request).Contains("a door creaked", StringComparison.Ordinal)));

            IReadOnlyList<ChatMessage> replacement = clientProvider.Requests[^1];
            // The settled speak exchange stays retained, the self-speech never arrives as a scene update, and the
            // fresh ordinary observation is delivered by exactly one runtime-authored exchange before the
            // current-scene suffix.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                replacement.Select(static message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, replacement[0].Text);
            FunctionCallContent retainedSpeak = Assert.Single(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionCallContent>()),
                call => call.CallId == "speak-call");
            Assert.Equal("Committed", retainedSpeak.Arguments!["speech"]?.ToString());
            FunctionResultContent spokenResult = Assert.Single(
                replacement.SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => result.CallId == "speak-call");
            Assert.Equal("Spoken through the configured voice.", spokenResult.Result?.ToString());
            Assert.Equal(1, GetSceneUpdateExchangeCount(replacement));
            string delivered = GetDeliveredSceneUpdates(replacement);
            Assert.Equal(1, CountOccurrences(delivered, "- a door creaked"));
            Assert.DoesNotContain("I said: Committed", delivered, StringComparison.Ordinal);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// Node exit remains terminal while several cue holds coexist: the session ends quietly with no replacement
    /// request, no fabricated replay, and no lifecycle work after teardown.
    /// </summary>
    [Fact]
    public async Task NodeExit_WithCoexistingContinuationHolds_EndsSessionQuietlyWithoutReplay()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechStarted(new SpeechSegmentMetadata("first-group", 0));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("second-group", 2));
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            _ = Assert.Single(clientProvider.Requests);

            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await TestUtils.WaitForFramesAsync(sceneTree, 4);

            Assert.True(clientProvider.EndedByCancellation());
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(mind.GetTimelineForTest());
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>Blank settlement releases only the matching grouped continuation lease.</summary>
    [Fact]
    public async Task GroupedContinuation_BlankSettlement_ReleasesOnlyItsMatchingHold()
        => await AssertTerminalContinuationSettlementAsync(SpeechSegmentSettlementKind.Blank);

    /// <summary>Failed settlement releases only the matching grouped continuation lease.</summary>
    [Fact]
    public async Task GroupedContinuation_FailedSettlement_ReleasesOnlyItsMatchingHold()
        => await AssertTerminalContinuationSettlementAsync(SpeechSegmentSettlementKind.Failed);

    /// <summary>Abandoned settlement releases only the matching grouped continuation lease.</summary>
    [Fact]
    public async Task GroupedContinuation_AbandonedSettlement_ReleasesOnlyItsMatchingHold()
        => await AssertTerminalContinuationSettlementAsync(SpeechSegmentSettlementKind.Abandoned);

    /// <summary>
    /// Same-group continuation leases retain their segment identity through AgenticMind: completing either segment
    /// cannot start the replacement request while the other is still unresolved.
    /// </summary>
    [Fact]
    public async Task GroupedContinuation_TwoOutstandingSegmentsRequireBothMatchingCompletions()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("same-group", 1));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("same-group", 2));
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);

            source.PublishCompletedSpeech("first continuation", new SpeechSegmentMetadata("same-group", 1));
            await mind.DrainPerceptionsForTestAsync();
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);

            source.PublishCompletedSpeech("second continuation", new SpeechSegmentMetadata("same-group", 2));
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);

            string delivered = GetDeliveredSceneUpdates(clientProvider.Requests[1]);
            Assert.Contains("first continuation … second continuation", delivered, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(delivered, "first continuation … second continuation"));
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// Once a prefix has been delivered by a retained synthetic exchange, a later continuation appears through a
    /// new runtime-authored scene-update exchange. The accepted exchanges stay retained unchanged.
    /// </summary>
    [Fact]
    public async Task GroupedContinuation_AfterAcceptedPrefix_RendersWithoutRewritingAcceptedExchange()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        CapturingTool tool = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCall("capture_context");
        TaskCompletionSource secondRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clientProvider.EnqueueHold(secondRequestStarted);
        clientProvider.EnqueueCall("capture_context");
        TaskCompletionSource fourthRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clientProvider.EnqueueHold(fourthRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider, tool);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await secondRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.PublishCompletedSpeech("accepted prefix", new SpeechSegmentMetadata("causal", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 4);
            await fourthRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, tool.CapturedContexts.Count);
            // The accepted third response confirmed the delivered watermark: the held request replays the earlier
            // synthetic exchange without redelivering its observations.
            IReadOnlyList<ChatMessage> heldRequest = clientProvider.Requests[3];
            Assert.Equal(1, GetSceneUpdateExchangeCount(heldRequest));
            Assert.Contains(
                "Heard `char:speaker` say to me: accepted prefix",
                GetDeliveredSceneUpdates(heldRequest),
                StringComparison.Ordinal);

            source.EmitSpeechResumed(new SpeechSegmentMetadata("causal", 1));
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            source.PublishCompletedSpeech("later continuation", new SpeechSegmentMetadata("causal", 1), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 5);

            IReadOnlyList<ChatMessage> continuedRequest = clientProvider.Requests[4];
            Assert.Equal(
                [
                    ChatRole.User,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.User,
                ],
                continuedRequest.Select(message => message.Role));
            // Retained real and synthetic exchanges stay interleaved in chronological order: each capture
            // exchange precedes the synthetic delivery materialised after it.
            Assert.Equal(
                ["capture_context", SyntheticSceneUpdateExchange.DeliveryToolName, "capture_context", SyntheticSceneUpdateExchange.DeliveryToolName],
                continuedRequest
                    .Where(static message => message.Role == ChatRole.Assistant)
                    .SelectMany(static message => message.Contents.OfType<FunctionCallContent>())
                    .Select(static call => call.Name));
            // The joined utterance is delivered by the second synthetic exchange without rewriting the retained
            // exchanges or redelivering the accepted prefix on its own.
            string delivered = GetDeliveredSceneUpdates(continuedRequest);
            Assert.Contains("accepted prefix … later continuation", delivered, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(delivered, "accepted prefix … later continuation"));
            Assert.Equal(2, GetSceneUpdateExchangeCount(continuedRequest));
        }
        finally
        {
            root.QueueFree();
            tool.Free();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// Consecutively completed speak batches accumulate as retained exchanges: every settled speak call and
    /// result replays in the later request in chronological order, committed self-speech never arrives as a
    /// scene update, and the fresh external speech is delivered by one runtime-authored exchange.
    /// </summary>
    [Fact]
    public async Task CompletedSpeakBatches_AccumulateAsRetainedExchangesInLaterRequests()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource fourthRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-1", "speak", new Dictionary<string, object?> { ["speech"] = "One." }));
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-2", "speak", new Dictionary<string, object?> { ["speech"] = "Two." }));
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent("speak-3", "speak", new Dictionary<string, object?> { ["speech"] = "Three." }));
        clientProvider.EnqueueHold(fourthRequestStarted);
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await fourthRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // All committed self speech settles on the timeline before the assertion request is triggered, so its
            // captured context is deterministic.
            await WaitUntilAsync(sceneTree, () => mind.GetTimelineForTest()
                .OfType<ObservedSpeech>()
                .Count(speech => speech.ActorId == owner.FullId) == 3);
            source.PublishCompletedSpeech("outer words", new SpeechSegmentMetadata("outer-group", 0), [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 5);

            IReadOnlyList<ChatMessage> latest = clientProvider.Requests[4];
            // All three settled speak exchanges stay retained in chronological order between the bootstrap input
            // and the fresh current-scene suffix, each followed by its automatic park's fabricated wait exchange,
            // and the fresh external speech is delivered by exactly one runtime-authored scene-update
            // exchange.
            Assert.Equal(
                [
                    ChatRole.User,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.Assistant, ChatRole.Tool,
                    ChatRole.User,
                ],
                latest.Select(static message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, latest[0].Text);
            Assert.Equal(
                ["One.", "Two.", "Three."],
                latest
                    .Where(static message => message.Role == ChatRole.Assistant)
                    .SelectMany(static message => message.Contents.OfType<FunctionCallContent>())
                    .Where(static call => call.Name == "speak")
                    .Select(static call => call.Arguments!["speech"]?.ToString()));
            // Committed self-speech never arrives as a scene update; only the external speech is delivered.
            string delivered = GetDeliveredSceneUpdates(latest);
            Assert.DoesNotContain("I said:", delivered, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(delivered, "Heard `char:speaker` say to me: outer words"));
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }
    /// <summary>
    /// An ordinary visual description at its provisional importance during held generation is delivered without
    /// cancellation and rendered through its type-owned safe fallback in accumulation order at the next natural
    /// boundary.
    /// </summary>
    [Fact]
    public async Task NotableVisualDescription_DuringGeneration_UsesTypeOwnedFallbackChronologically()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CapturingTool tool = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldUntilReleasedCall(firstRequestStarted, releaseGeneration, "capture_context");
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
            Tools = [tool],
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new RouteObservation("world.changed"));
            mind.ObserveForTest(new ObservedVisualDescription("char:coat", "A weathered red coat."));
            // The visual description crossed the threshold as an ordinary delivery: the generation still holds.
            _ = Assert.Single(clientProvider.Requests);
            _ = releaseGeneration.TrySetResult();

            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            string delivered = GetDeliveredSceneUpdates(clientProvider.Requests[1]);
            Assert.Contains("((Received world.changed event.))", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("weathered red coat", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("vision.description", delivered, StringComparison.Ordinal);

            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);

            IReadOnlyList<AgentObservation> timeline = mind.GetTimelineForTest();
            Assert.Collection(
                timeline,
                observation => Assert.IsType<RouteObservation>(observation));
        }
        finally
        {
            mind.Free();
            tool.Free();
            clientProvider.Free();
            player.Free();
        }
    }
    /// <summary>Ungrouped external speech retains ordinary fresh invalidation and delivery behaviour.</summary>
    [Fact]
    public async Task UngroupedExternalSpeech_StillInvalidatesAndDeliversWithoutContinuationHold()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.PublishCompletedSpeech("ordinary external speech", declaredRecipients: [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);

            Assert.Equal(1, GetSceneUpdateExchangeCount(clientProvider.Requests[1]));
            Assert.Contains(
                "ordinary external speech",
                GetDeliveredSceneUpdates(clientProvider.Requests[1]),
                StringComparison.Ordinal);
            _ = Assert.Single(mind.GetTimelineForTest().OfType<ObservedSpeech>());
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// The anti-monopoly path: while the agent parks on <c>wait</c> with the decision poll idle between cadence
    /// boundaries, an attended speaker's start nudges an out-of-cadence evaluation whose deferred verdict keeps
    /// the agent parked, and the attended speaker's end — the reply window — nudges the evaluation whose immediate
    /// verdict completes the wait through its normal payload-free result; the runner then continues to its next
    /// provider request exactly as after any tool.
    /// </summary>
    [Fact]
    public async Task AttendedSpeakerEnd_NudgesWaitDecisionToAct_CompletesWaitAndRunnerContinues()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCall("wait");
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        ScriptedWaitDecisionClient waitDecision = new(WaitVerdict.NoReason);
        mind.SetSceneDecisionClientForTesting(waitDecision);
        // Deferred verdicts arm no deadline that could expire inside the observation window.
        mind.SetWaitTimingForTesting(ScriptedWaitVerdicts.NoDeadlines);
        // The cadence never elapses inside the observation window: every evaluation below is nudge-driven.
        mind.WaitEvaluationIntervalSeconds = 120f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => mind.HasActiveObservationWait);
            _ = Assert.Single(clientProvider.Requests);

            // The attended speaker's start nudges an immediate evaluation; the deferred verdict keeps the wait.
            source.BeginSpeechWindow();
            source.EmitSpeechStarted(new SpeechSegmentMetadata("reply-group", 0));
            await WaitUntilAsync(sceneTree, () => waitDecision.Requests.Count >= 1);
            _ = Assert.Single(waitDecision.Requests);
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            Assert.True(mind.HasActiveObservationWait);
            _ = Assert.Single(clientProvider.Requests);

            // The reply window: the attended speaker's end nudges the evaluation whose immediate verdict wakes
            // the wait through its normal completion, and the runner continues to its next provider request.
            source.PublishCompletedSpeech(
                "Could you give me a hand over here?",
                metadata: new SpeechSegmentMetadata("reply-group", 0),
                declaredRecipients: [owner.FullId]);
            await mind.DrainPerceptionsForTestAsync();
            waitDecision.Verdict = WaitVerdict.ActNow;
            source.EndSpeechWindow();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);

            Assert.Equal(2, waitDecision.Requests.Count);
            Assert.False(((JsonElement)waitDecision.Requests[1].Evidence).TryGetProperty("trigger", out _));
            Assert.False(mind.HasActiveObservationWait);
            Assert.Contains(
                clientProvider.Requests[1].SelectMany(static message => message.Contents.OfType<FunctionResultContent>()),
                result => (result.Result?.ToString() ?? string.Empty).Contains(
                    "Wait ended: circumstances may call for you to act.",
                    StringComparison.Ordinal));
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// The wait gate's decision-payload dumps write through the real <c>Mind</c> wait path when
    /// <c>Diagnostics:AI:EnableDecisionPayloadLogging</c> is on — one self-describing file per evaluation under the
    /// <c>wait</c> question-category directory — and a mind leaving the toggle off writes nothing.
    /// </summary>
    [Fact]
    public async Task WaitDecisionPayloadDumps_WriteThroughRealWaitPath_WhenToggleEnabled()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        string dumpRoot = Path.Combine(Path.GetTempPath(), "AlleyCat.WaitDumpTests", Guid.NewGuid().ToString("N"));
        DecisionPayloadDumpRecorder.SetRootPathOverrideForTesting(dumpRoot);
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();

        try
        {
            // Toggle on through the mind's diagnostics loader: the wait gate consults it exactly as the session
            // transcript gate does, so the process-wide test clamp stays bypassed by injection, not by production.
            ScriptedSessionClientProvider clientProvider = new();
            clientProvider.EnqueueCall("wait");
            clientProvider.EnqueueHoldForever();
            TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
            mind.SetDiagnosticsSettingsLoaderForTesting(() => new AIDiagnosticsSettings(
                EnableRequestResponseLogging: false,
                EnableReasoningLogging: true,
                EnableSessionTranscriptLogging: false,
                EnableDecisionPayloadLogging: true));
            mind.SetSceneDecisionClientForTesting(new ScriptedWaitDecisionClient(WaitVerdict.ActNow));
            mind.WaitEvaluationIntervalSeconds = 0.05f;
            Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
            root.QueueFree();
            clientProvider.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);

            string waitDirectory = CategoryDumpDirectory(dumpRoot, "owner", "wait");
            string dumpFile = Assert.Single(Directory.GetFiles(waitDirectory));
            Assert.EndsWith("_char-owner_Cadence_now.json", Path.GetFileName(dumpFile), StringComparison.Ordinal);
            using (var dump = JsonDocument.Parse(File.ReadAllText(dumpFile)))
            {
                JsonElement dumpRootElement = dump.RootElement;
                Assert.Equal("now", dumpRootElement.GetProperty("verdict").GetString());
                Assert.Equal(
                    ["response", "initiative"],
                    dumpRootElement.GetProperty("questions").EnumerateArray()
                        .Select(static question => question.GetProperty("name").GetString()));
                Assert.Equal(
                    ["expecting_arrived", "must_act"],
                    dumpRootElement.GetProperty("answers").EnumerateArray()
                        .Select(static answer => answer.GetProperty("choice").GetString()));
                Assert.Equal(
                    "now",
                    dumpRootElement.GetProperty("waitResolution").GetProperty("step").GetString());
            }

            // Toggle off: an identical wait through a mind inheriting the default (test-clamped) settings writes
            // no further dumps of any category.
            Hearing quietHearing = new();
            TestVoice quietOwnerVoice = new()
            {
                Id = "quiet-owner-voice",
            };
            TestVoice quietSource = new()
            {
                Id = "quiet-speaker-voice",
            };
            TestCharacter quietOwner = new(quietHearing, quietOwnerVoice);
            TestCharacter quietSpeaker = new(quietSource)
            {
                Id = "quietspeaker",
            };
            FixturePlayerCharacter quietPlayer = new();
            ScriptedSessionClientProvider quietProvider = new();
            quietProvider.EnqueueCall("wait");
            quietProvider.EnqueueHoldForever();
            TestAgenticMind quietMind = CreateVoiceRoutedMind(quietOwner, quietSpeaker, quietPlayer, quietProvider);
            quietMind.SetSceneDecisionClientForTesting(new ScriptedWaitDecisionClient(WaitVerdict.ActNow));
            quietMind.WaitEvaluationIntervalSeconds = 0.05f;
            Node quietRoot = AddVoiceRoute(sceneTree, quietHearing, quietOwnerVoice, quietSource, quietMind);

            await WaitUntilAsync(sceneTree, () => quietProvider.Requests.Count >= 2);
            await TestUtils.WaitForFramesAsync(sceneTree, 2);

            _ = Assert.Single(Directory.GetFiles(waitDirectory));
            Assert.False(Directory.Exists(CategoryDumpDirectory(dumpRoot, "owner", "gaze")));
            quietRoot.QueueFree();
            quietProvider.Free();
            quietPlayer.Free();
        }
        finally
        {
            DecisionPayloadDumpRecorder.SetRootPathOverrideForTesting(null);
            if (Directory.Exists(dumpRoot))
            {
                Directory.Delete(dumpRoot, recursive: true);
            }

            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A deferred verdict's dump records both answers and the resolved deadline: the first deferral arms its
    /// timeout (<c>arm-…s</c>) and a later, no-sooner deferral keeps it (<c>keep-…s</c>), never extending it.
    /// </summary>
    [Fact]
    public async Task WaitDecisionPayloadDump_DeferredVerdict_DumpsArmedThenKeptDeadline()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        string dumpRoot = Path.Combine(Path.GetTempPath(), "AlleyCat.WaitDumpTests", Guid.NewGuid().ToString("N"));
        DecisionPayloadDumpRecorder.SetRootPathOverrideForTesting(dumpRoot);
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCall("wait");
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        mind.SetDiagnosticsSettingsLoaderForTesting(() => new AIDiagnosticsSettings(
            EnableRequestResponseLogging: false,
            EnableReasoningLogging: true,
            EnableSessionTranscriptLogging: false,
            EnableDecisionPayloadLogging: true));
        ScriptedWaitDecisionClient waitDecision = new(WaitVerdict.MayAct);
        mind.SetSceneDecisionClientForTesting(waitDecision);
        mind.SetWaitTimingForTesting(new DecisionWaitTimingSettings(3600d, 600d, 3600d, 0d));
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => waitDecision.Requests.Count >= 2);
            await TestUtils.WaitForFramesAsync(sceneTree, 2);

            string[] files = [.. Directory.GetFiles(CategoryDumpDirectory(dumpRoot, "owner", "wait")).Order(StringComparer.Ordinal)];
            Assert.True(files.Length >= 2, $"Expected at least two wait dumps; found {files.Length}.");
            Assert.EndsWith("_char-owner_Cadence_arm-600.0s.json", Path.GetFileName(files[0]), StringComparison.Ordinal);
            Assert.Matches(@"_char-owner_Cadence_keep-\d+\.\ds\.json$", Path.GetFileName(files[1]));

            using var armed = JsonDocument.Parse(File.ReadAllText(files[0]));
            JsonElement resolution = armed.RootElement.GetProperty("waitResolution");
            Assert.Equal("armed", resolution.GetProperty("step").GetString());
            Assert.Equal("may_act", resolution.GetProperty("arm").GetString());
            Assert.Equal(600d, resolution.GetProperty("requestedSeconds").GetDouble());
            Assert.Equal("decision", resolution.GetProperty("deadlineSource").GetString());
            Assert.Equal(
                ["not_expecting", "may_act"],
                armed.RootElement.GetProperty("answers").EnumerateArray()
                    .Select(static answer => answer.GetProperty("choice").GetString()));

            using var kept = JsonDocument.Parse(File.ReadAllText(files[1]));
            JsonElement keptResolution = kept.RootElement.GetProperty("waitResolution");
            Assert.Equal("kept", keptResolution.GetProperty("step").GetString());
            Assert.True(keptResolution.GetProperty("deadlineInSeconds").GetDouble() < 600d);
            Assert.True(mind.HasActiveObservationWait);
        }
        finally
        {
            DecisionPayloadDumpRecorder.SetRootPathOverrideForTesting(null);
            if (Directory.Exists(dumpRoot))
            {
                Directory.Delete(dumpRoot, recursive: true);
            }

            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// A failed wait evaluation dumps its own <c>failed</c>-verdict file — the failure detail the monopoly
    /// investigation needs — and the wait poll survives to evaluate again instead of the logging path killing it.
    /// </summary>
    [Fact]
    public async Task WaitDecisionPayloadDump_FailureVerdict_DumpsFailedFileAndKeepsPollAlive()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        string dumpRoot = Path.Combine(Path.GetTempPath(), "AlleyCat.WaitDumpTests", Guid.NewGuid().ToString("N"));
        DecisionPayloadDumpRecorder.SetRootPathOverrideForTesting(dumpRoot);
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCall("wait");
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        mind.SetDiagnosticsSettingsLoaderForTesting(() => new AIDiagnosticsSettings(
            EnableRequestResponseLogging: false,
            EnableReasoningLogging: true,
            EnableSessionTranscriptLogging: false,
            EnableDecisionPayloadLogging: true));
        ScriptedWaitDecisionClient waitDecision = new(WaitVerdict.ActNow)
        {
            Failure = DecisionFailure.Timeout,
        };
        mind.SetSceneDecisionClientForTesting(waitDecision);
        // The failures' no-reason deadline must not expire inside the observation window.
        mind.SetWaitTimingForTesting(ScriptedWaitVerdicts.NoDeadlines);
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            // Two failed evaluations prove the poll survived its first contained failure and dumped both.
            await WaitUntilAsync(sceneTree, () => waitDecision.Requests.Count >= 2);
            await TestUtils.WaitForFramesAsync(sceneTree, 2);

            string waitDirectory = CategoryDumpDirectory(dumpRoot, "owner", "wait");
            Assert.Contains(
                Directory.GetFiles(waitDirectory),
                file => file.EndsWith("_char-owner_Cadence_failed.json", StringComparison.Ordinal));
            string firstFailedDump = Directory.GetFiles(waitDirectory).Order(StringComparer.Ordinal).First();
            using (var failedDump = JsonDocument.Parse(File.ReadAllText(firstFailedDump)))
            {
                Assert.Equal("decision failure Timeout", failedDump.RootElement.GetProperty("failure").GetString());
                // A failure arms the no-reason timeout for timing; the dump records it.
                JsonElement failedResolution = failedDump.RootElement.GetProperty("waitResolution");
                Assert.Equal("failed", failedResolution.GetProperty("step").GetString());
                Assert.Equal("no_reason", failedResolution.GetProperty("arm").GetString());
                Assert.Equal(3600d, failedResolution.GetProperty("requestedSeconds").GetDouble());
                Assert.Equal("decision", failedResolution.GetProperty("deadlineSource").GetString());
                Assert.True(failedResolution.GetProperty("deadlineInSeconds").GetDouble() > 3500d);
            }
            Assert.True(mind.HasActiveObservationWait);
            _ = Assert.Single(clientProvider.Requests);
        }
        finally
        {
            DecisionPayloadDumpRecorder.SetRootPathOverrideForTesting(null);
            if (Directory.Exists(dumpRoot))
            {
                Directory.Delete(dumpRoot, recursive: true);
            }

            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// Default session parking: a settled <c>speak</c> batch parks the session unconditionally through the
    /// decision-wait gate — the next provider request issues only after the gate's act verdict — and the park
    /// appears in the model's own history as a fabricated <c>wait</c> exchange in exactly the wire shape of a
    /// real wait: an argument-less assistant call and its payload-free result.
    /// </summary>
    [Fact]
    public async Task Speak_ParksSession_AndFabricatesWaitExchange()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(new FunctionCallContent(
            "speak-call",
            "speak",
            new Dictionary<string, object?> { ["speech"] = "Hello there." }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        mind.SetSceneDecisionClientForTesting(new ScriptedWaitDecisionClient(WaitVerdict.ActNow));
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            // The next request issues only after the wait gate's act verdict ends the park.
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            Assert.False(mind.HasActiveObservationWait);

            IReadOnlyList<ChatMessage> nextRequest = clientProvider.Requests[1];
            FunctionCallContent fabricatedCall = Assert.Single(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionCallContent>(),
                call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            Assert.Equal("wait", fabricatedCall.Name);
            FunctionResultContent fabricatedResult = Assert.Single(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionResultContent>(),
                result => result.CallId == fabricatedCall.CallId);
            Assert.Contains(
                "Wait ended: circumstances may call for you to act.",
                fabricatedResult.Result?.ToString() ?? string.Empty,
                StringComparison.Ordinal);

            // The fabricated exchange follows the speak exchange it represents, keeping the retained order
            // speak → wait → next turn.
            int speakResultIndex = FindContentMessageIndex(
                nextRequest,
                content => content is FunctionResultContent { CallId: "speak-call" });
            int fabricatedCallIndex = FindContentMessageIndex(
                nextRequest,
                content => content is FunctionCallContent { CallId: { } callId }
                    && callId == fabricatedCall.CallId);
            Assert.True(fabricatedCallIndex > speakResultIndex);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// Production speech boundary: a <c>speak</c> call the real speech tool rejects in validation returns
    /// normally but never reaches playback hand-off, so it committed no action — the batch never parks: the wait
    /// gate is never entered and the next ordinary request carries no fabricated park exchange.
    /// </summary>
    [Fact]
    public async Task Speak_RejectedBeforeHandOff_DoesNotPark()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(new FunctionCallContent(
            "speak-call",
            "speak",
            new Dictionary<string, object?>
            {
                ["speech"] = "Hello there.",
                ["recipients"] = new[] { "char:nobody" },
            }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        ScriptedWaitDecisionClient waitDecision = new(WaitVerdict.ActNow);
        mind.SetSceneDecisionClientForTesting(waitDecision);
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);

            IReadOnlyList<ChatMessage> nextRequest = clientProvider.Requests[1];
            FunctionResultContent speakResult = Assert.Single(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionResultContent>(),
                static result => result.CallId == "speak-call");
            Assert.StartsWith("Cannot speak:", speakResult.Result?.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionCallContent>(),
                static call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            Assert.Empty(waitDecision.Requests);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// Production wait boundary: a trailing explicit <c>wait</c> the real wait tool rejects before entering
    /// the gate (an invalid duration) never paused the session, so it cannot suppress the park the handed-off
    /// <c>speak</c> committed — the session parks through the gate and the next ordinary request carries the
    /// fabricated park exchange after the batch.
    /// </summary>
    [Fact]
    public Task Speak_WithRejectedTrailingWait_StillParks() => VerifyRejectedWaitAsync(false);

    /// <summary>A valid explicit wait whose client cannot be acquired must not suppress the committed speech's park.</summary>
    [Fact]
    public Task Speak_WithClientAcquisitionFailure_StillParks() => VerifyRejectedWaitAsync(true);

    private static async Task VerifyRejectedWaitAsync(bool failAcquisition)
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent(
                "speak-call",
                "speak",
                new Dictionary<string, object?> { ["speech"] = "Hello there." }),
            new FunctionCallContent(
                "wait-call",
                "wait",
                new Dictionary<string, object?> { ["seconds"] = failAcquisition ? 30f : -1f }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        ScriptedWaitDecisionClient waitDecision = new(WaitVerdict.ActNow);
        int acquisitions = 0;
        mind.SetSceneDecisionClientLoaderForTesting(() => ++acquisitions == 1 && failAcquisition
            ? throw new DecisionException(DecisionFailure.Configuration, "Scripted acquisition failure.") : waitDecision);
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);

            IReadOnlyList<ChatMessage> nextRequest = clientProvider.Requests[1];
            List<FunctionResultContent> results =
                [.. nextRequest.SelectMany(static message => message.Contents).OfType<FunctionResultContent>()];
            Assert.Equal(
                "Spoken through the configured voice.",
                Assert.Single(results, static result => result.CallId == "speak-call").Result?.ToString());
            Assert.StartsWith(
                "The action failed:",
                Assert.Single(results, static result => result.CallId == "wait-call").Result?.ToString(),
                StringComparison.Ordinal);
            FunctionCallContent fabricatedCall = Assert.Single(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionCallContent>(),
                static call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            int waitResultIndex = FindContentMessageIndex(
                nextRequest,
                static content => content is FunctionResultContent { CallId: "wait-call" });
            int fabricatedCallIndex = FindContentMessageIndex(
                nextRequest,
                content => content is FunctionCallContent { CallId: { } callId } && callId == fabricatedCall.CallId);
            Assert.True(fabricatedCallIndex > waitResultIndex);
            Assert.NotEmpty(waitDecision.Requests);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// The batching contract: a response carrying two <c>speak</c> invocations performs both together
    /// without interruption — both results settle in one exchange — and exactly one automatic pause follows the
    /// last of them, represented by a single fabricated <c>wait</c> exchange after the batch.
    /// </summary>
    [Fact]
    public async Task Speak_Batch_PerformsTogetherAndParksOnceAfter()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCallBatch(
            new FunctionCallContent(
                "speak-call-1",
                "speak",
                new Dictionary<string, object?> { ["speech"] = "Hello there." }),
            new FunctionCallContent(
                "speak-call-2",
                "speak",
                new Dictionary<string, object?> { ["speech"] = "Can I ask you something?" }));
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        mind.SetSceneDecisionClientForTesting(new ScriptedWaitDecisionClient(WaitVerdict.ActNow));
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);

            // Both calls of the batch executed together: one assistant exchange carries both calls and both
            // results, with no pause between them.
            IReadOnlyList<ChatMessage> nextRequest = clientProvider.Requests[1];
            Assert.Contains(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionResultContent>(),
                result => result.CallId == "speak-call-1");
            Assert.Contains(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionResultContent>(),
                result => result.CallId == "speak-call-2");

            // Exactly one automatic pause followed the last call of the batch, recorded as one fabricated wait
            // exchange after both speak results.
            FunctionCallContent fabricatedCall = Assert.Single(
                nextRequest.SelectMany(static message => message.Contents).OfType<FunctionCallContent>(),
                call => call.CallId.StartsWith("runtime-session-park-", StringComparison.Ordinal));
            Assert.Equal("wait", fabricatedCall.Name);
            int lastSpeakResultIndex = FindContentMessageIndex(
                nextRequest,
                content => content is FunctionResultContent { CallId: "speak-call-2" });
            int fabricatedCallIndex = FindContentMessageIndex(
                nextRequest,
                content => content is FunctionCallContent { CallId: { } callId } && callId == fabricatedCall.CallId);
            Assert.True(fabricatedCallIndex > lastSpeakResultIndex);
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    /// <summary>
    /// An ordinary notable signal during generation leaves the held request untouched until the next request
    /// boundary materialises its canonical context.
    /// </summary>
    [Fact]
    public async Task NotableSignal_DuringGeneration_DoesNotAffectActiveRequest()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new TestObservation(1f, "bridge"));

            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            // Delivery scheduling is payload-free and cannot send a second request while the original generation
            // remains active.
            Assert.DoesNotContain(loggerProvider.Entries, entry => entry.Level == LogLevel.Error);
            _ = Assert.Single(clientProvider.Requests);

            // Canonical context consumes scheduling pressure only after response confirmation.

            // Node exit ends the still-held generation quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            Assert.Equal(["bridge"], TimelineValues(mind));
        }
        finally
        {
            mind.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// A second ordinary notable signal during generation likewise leaves the active request intact.
    /// </summary>
    [Fact]
    public async Task RepeatedNotableSignals_DuringGeneration_DoNotAffectActiveRequest()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new TestObservation(1f, "bridge"));

            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            // The active request's canonical context was already materialised and cannot gain a second request.
            Assert.DoesNotContain(loggerProvider.Entries, entry => entry.Level == LogLevel.Error);
            _ = Assert.Single(clientProvider.Requests);

            // Canonical context consumes scheduling pressure only after response confirmation.

            // Node exit ends the still-held generation quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            Assert.Equal(["bridge"], TimelineValues(mind));
        }
        finally
        {
            mind.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// A fresh speech event invalidates stale generation and the replacement request materialises canonical timeline
    /// context without an out-of-band payload.
    /// </summary>
    [Fact]
    public async Task FreshSpeech_SupersedesGenerationThroughCanonicalContext()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new ObservedSpeech("char:someone-else", "You there?", ["char:owner"]));

            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            // The stale generation was invalidated and replaced, and the replacement delivers the speech through
            // one runtime-authored scene-update exchange materialised at the replacement boundary.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                clientProvider.Requests[1].Select(message => message.Role));
            Assert.DoesNotContain(loggerProvider.Entries, entry => entry.Level == LogLevel.Error);

            // The fresh event stays in the persistent timeline until context confirmation.

            // Node exit ends the still-held replacement request quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
        }
        finally
        {
            mind.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// An ordinary pending window followed by a fresh observation coalesces in FIFO order into exactly one
    /// event-timeline message on the single fresh replacement request.
    /// </summary>
    [Fact]
    public async Task OrdinaryAndFreshObservations_CoalesceFIFOIntoOneFreshReplacementRequest()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mind.ObserveForTest(new TestObservation(1f, "ordinary-event"));
            await TestUtils.WaitForFramesAsync(sceneTree, 4);
            mind.ObserveForTest(new TestObservation(1f, "fresh-event", Fresh: true));

            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);
            IReadOnlyList<ChatMessage> freshRequest = clientProvider.Requests[1];
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                freshRequest.Select(message => message.Role));
            // Both windows coalesce into exactly one runtime-authored scene-update exchange in FIFO order: the
            // ordinary event's rendered record precedes the fresh event's record.
            Assert.Equal(1, GetSceneUpdateExchangeCount(freshRequest));
            string delivered = GetDeliveredSceneUpdates(freshRequest);
            int ordinary = delivered.IndexOf("- ordinary-event", StringComparison.Ordinal);
            int fresh = delivered.IndexOf("- fresh-event", StringComparison.Ordinal);
            Assert.True(
                ordinary >= 0 && fresh > ordinary,
                $"The scene-update delivery must render both windows in FIFO order: '{delivered}'");

            // Node exit ends the held replacement request quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
        }
        finally
        {
            mind.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// Node exit cancels an in-flight generation request: the session ends quietly without retry and without
    /// backend-failure diagnostics, while the Mind timeline persists.
    /// </summary>
    [Fact]
    public async Task NodeExit_DuringGeneration_EndsSessionQuietlyWithoutRetryOrBackendFailure()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(requestStarted);
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);
        // Sub-threshold: the observation must not interrupt the held generation, unlike node exit.
        mind.ObserveForTest(new TestObservation(0.5f, "persisted"));

        try
        {
            await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            _ = Assert.Single(clientProvider.Requests);
            Assert.DoesNotContain(
                loggerProvider.Entries,
                entry => entry.Level == LogLevel.Error);
            Assert.Equal(["persisted"], TimelineValues(mind));
        }
        finally
        {
            mind.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// Node exit while a tool is in flight settles the tool work without successful observation, and the session
    /// ends quietly without backend-failure diagnostics.
    /// </summary>
    [Fact]
    public async Task NodeExit_DuringToolPhase_SettlesToolWorkWithoutObservation()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        BlockingTool tool = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueCall(BlockingTool.ToolNameValue);
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
            Tools = [tool],
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await tool.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, () => tool.ObservedCancellation);
            await TestUtils.WaitForFramesAsync(sceneTree, 6);

            Assert.True(tool.ObservedCancellation, "Node exit must cancel the in-flight tool work.");
            // The session ended without another request: the tool phase never resumed generation.
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(TimelineValues(mind));
            Assert.DoesNotContain(
                loggerProvider.Entries,
                entry => entry.Level == LogLevel.Error);
        }
        finally
        {
            mind.Free();
            tool.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// The Mind forwards its configured invalid-response recovery budget to the active runner. Invalid provider
    /// output is discarded without tool effects, and exhaustion remains contained by <see cref="AgenticMind" />.
    /// </summary>
    [Fact]
    public async Task Session_InvalidResponseRecoveryBudget_IsForwardedToContainedLifecycleFailure()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        using RecordingLoggerProvider loggerProvider = new();
        Game.Instance.GetRequiredService<ILoggerFactory>().AddProvider(loggerProvider);
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        CapturingTool tool = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueInvalidResponse();
        clientProvider.EnqueueInvalidResponse();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
            Tools = [tool],
            InvalidResponseRecoveryBudget = 2,
            InvalidResponseRecoveryBackoffSeconds = [0f],
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await WaitUntilAsync(
                sceneTree,
                () => loggerProvider.Entries.Any(entry =>
                    entry.Level == LogLevel.Error
                    && entry.Exception is AgentSessionException
                    && entry.Exception.Message.Contains("invalid response recovery budget", StringComparison.Ordinal)));

            Assert.Equal(2, clientProvider.Requests.Count);
            Assert.Empty(tool.CapturedContexts);
            Assert.All(
                clientProvider.Requests,
                request => Assert.Equal([ChatRole.User, ChatRole.User], request.Select(message => message.Role)));
            _ = Assert.Single(
                loggerProvider.Entries,
                entry => entry.Level == LogLevel.Error && entry.Exception is AgentSessionException);
        }
        finally
        {
            mind.Free();
            tool.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    /// <summary>
    /// The pending-window delivery is one runtime-authored scene-update exchange per request: an empty pending
    /// window creates no exchange, and pending observations consolidate into a single exchange whose tool result
    /// renders every entry in timeline order on lines joined by exactly one newline, with no model-facing
    /// newly-presented marking and no event-history section.
    /// </summary>
    [Fact]
    public async Task Session_SceneUpdateDelivery_ConsolidatesPendingObservationsIntoOneSyntheticExchange()
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        TestCharacter owner = new();
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CapturingTool tool = new();
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHoldUntilReleasedCall(firstRequestStarted, releaseGeneration, "capture_context");
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = new(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
            Tools = [tool],
        };
        mind.SetSceneContextLoaderForTesting(() => new SceneContext([owner, player]));
        // Exact request-shape expectations pin the default `tools` visual-context mode, keeping this suite
        // independent of a developer machine's `AI:VisualContextMode` override.
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // The held first request has an empty pending window: no synthetic exchange exists, and the request
            // is the bootstrap input followed by the fresh current-scene status.
            Assert.Equal(0, GetSceneUpdateExchangeCount(clientProvider.Requests[0]));
            Assert.Equal(
                [ChatRole.User, ChatRole.User],
                clientProvider.Requests[0].Select(message => message.Role));

            mind.ObserveForTest(new TestObservation(1f, "first-event"));
            mind.ObserveForTest(new TestObservation(1f, "second-event"));
            _ = releaseGeneration.TrySetResult();
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count >= 2);

            IReadOnlyList<ChatMessage> nextRequest = clientProvider.Requests[1];
            // Exactly one runtime-authored exchange consolidates both pending observations after the retained
            // capture exchange and before the fresh current-scene suffix.
            Assert.Equal(
                [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
                nextRequest.Select(message => message.Role));
            Assert.Equal(1, GetSceneUpdateExchangeCount(nextRequest));
            string delivered = GetDeliveredSceneUpdates(nextRequest);
            // Entries are joined with exactly one newline (each entry carries its own timestamp suffix, so the
            // join is asserted structurally between the two entries).
            int firstEvent = delivered.IndexOf("- first-event", StringComparison.Ordinal);
            int secondEvent = delivered.IndexOf("- second-event", StringComparison.Ordinal);
            Assert.True(
                firstEvent >= 0 && secondEvent > firstEvent,
                $"Both events must render in timeline order: '{delivered}'");
            Assert.Equal(1, CountOccurrences(delivered[firstEvent..secondEvent], "\n"));
            // No model-facing newly-presented marking or event-history section exists.
            Assert.DoesNotContain("[new]", delivered, StringComparison.Ordinal);
            Assert.DoesNotContain("<Event History>", delivered, StringComparison.Ordinal);

            // Node exit ends the still-held replacement request quietly.
            (sceneTree.CurrentScene ?? sceneTree.Root).RemoveChild(mind);
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);
        }
        finally
        {
            mind.Free();
            tool.Free();
            clientProvider.Free();
            player.Free();
        }
    }

    private static TestAgenticMind CreateVoiceRoutedMind(
        TestCharacter owner,
        TestCharacter speaker,
        FixturePlayerCharacter player,
        ScriptedSessionClientProvider clientProvider,
        params AgentTool[] tools)
        => CreateVoiceRoutedMind(owner, speaker, player, clientProvider, extraSceneMember: null, attendSpeaker: true, tools);

    private static TestAgenticMind CreateVoiceRoutedMind(
        TestCharacter owner,
        TestCharacter speaker,
        FixturePlayerCharacter player,
        ScriptedSessionClientProvider clientProvider,
        ICharacter? extraSceneMember,
        params AgentTool[] tools)
        => CreateVoiceRoutedMind(owner, speaker, player, clientProvider, extraSceneMember, attendSpeaker: true, tools);

    private static TestAgenticMind CreateVoiceRoutedMind(
        TestCharacter owner,
        TestCharacter speaker,
        FixturePlayerCharacter player,
        ScriptedSessionClientProvider clientProvider,
        ICharacter? extraSceneMember,
        bool attendSpeaker,
        params AgentTool[] tools)
    {
        var mind = new TestAgenticMind(owner)
        {
            SystemInstruction = new PromptStack { Sections = [new TextPromptSection { Text = "static", Name = "Static" }] },
            ClientProvider = clientProvider,
            Tools = [.. tools],
        };
        mind.SetSceneContextLoaderForTesting(
            () => new SceneContext(extraSceneMember is null ? [owner, speaker, player] : [owner, speaker, player, extraSceneMember]));
        mind.SetVisualContextModeLoaderForTesting(() => VisualContextMode.Tools);
        // The session's automatic post-behaviour park resolves immediately for every voice-routed mind:
        // an always-act wait client on a fast cadence keeps consecutive-turn fixtures as fast as before parking
        // existed, while facts that configure their own wait clients or cadences override these afterwards.
        mind.SetSceneDecisionClientForTesting(new ScriptedWaitDecisionClient(WaitVerdict.ActNow));
        mind.WaitEvaluationIntervalSeconds = 0.05f;
        mind.AddChild(new SpeechPerception());
        // Start and resume cues are gated by source-generic attention, so the routed speaker stays attended for
        // the whole session without relying on decay-sensitive defaults.
        mind.AttentionDecayPerSecond = 0f;
        if (attendSpeaker)
        {
            mind.ReinforceAttentionForTest(speaker.FullId);
        }

        return mind;
    }

    private static Node AddVoiceRoute(
        SceneTree sceneTree,
        Hearing hearing,
        TestVoice ownerVoice,
        TestVoice source,
        TestAgenticMind mind,
        params Node[] extraNodes)
    {
        var root = new Node();
        root.AddChild(hearing);
        root.AddChild(ownerVoice);
        root.AddChild(source);
        root.AddChild(mind);
        foreach (Node extraNode in extraNodes)
        {
            root.AddChild(extraNode);
        }

        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(root);
        return root;
    }

    /// <summary>
    /// Routes one shared source voice to several Mind fixtures under a single root, so every listener hears the
    /// same speech while each Mind keeps its own hearing, owner voice, session, and scripted provider.
    /// </summary>
    private static Node AddSharedVoiceRoute(
        SceneTree sceneTree,
        TestVoice source,
        params (Hearing Hearing, TestVoice OwnerVoice, TestAgenticMind Mind)[] listeners)
    {
        var root = new Node();
        root.AddChild(source);
        foreach ((Hearing hearing, TestVoice ownerVoice, TestAgenticMind mind) in listeners)
        {
            root.AddChild(hearing);
            root.AddChild(ownerVoice);
            root.AddChild(mind);
        }

        (sceneTree.CurrentScene ?? sceneTree.Root).AddChild(root);
        return root;
    }

    private static async Task AssertTerminalContinuationSettlementAsync(SpeechSegmentSettlementKind settlement)
    {
        SceneTree sceneTree = TestUtils.GetSceneTree();
        Hearing hearing = new();
        TestVoice ownerVoice = new()
        {
            Id = "owner-voice",
        };
        TestVoice source = new()
        {
            Id = "external-voice",
        };
        TestCharacter owner = new(hearing, ownerVoice);
        TestCharacter speaker = new(source)
        {
            Id = "speaker",
        };
        FixturePlayerCharacter player = new();
        TaskCompletionSource firstRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClientProvider clientProvider = new();
        clientProvider.EnqueueHold(firstRequestStarted);
        clientProvider.EnqueueHoldForever();
        TestAgenticMind mind = CreateVoiceRoutedMind(owner, speaker, player, clientProvider);
        Node root = AddVoiceRoute(sceneTree, hearing, ownerVoice, source, mind);

        try
        {
            await firstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("terminal", 1));
            source.EmitSpeechResumed(new SpeechSegmentMetadata("other-terminal", 1));
            await WaitUntilAsync(sceneTree, clientProvider.EndedByCancellation);

            source.EmitSpeechSettlement(new SpeechSegmentMetadata("terminal", 1), settlement);
            await TestUtils.WaitForFramesAsync(sceneTree, 3);
            _ = Assert.Single(clientProvider.Requests);
            Assert.Empty(mind.GetTimelineForTest());

            source.EmitSpeechSettlement(new SpeechSegmentMetadata("other-terminal", 1), settlement);
            await WaitUntilAsync(sceneTree, () => clientProvider.Requests.Count == 2);
            Assert.Equal(
                [ChatRole.User, ChatRole.User],
                clientProvider.Requests[1].Select(message => message.Role));
            Assert.Equal(AgenticMind.SessionBootstrapInput, clientProvider.Requests[1][0].Text);
            // No speech committed, so no synthetic scene-update exchange exists.
            Assert.Equal(0, GetSceneUpdateExchangeCount(clientProvider.Requests[1]));
            Assert.Empty(mind.GetTimelineForTest());
        }
        finally
        {
            root.QueueFree();
            clientProvider.Free();
            player.Free();
            await TestUtils.WaitForFramesAsync(sceneTree, 2);
        }
    }

    private static int CountOccurrences(string value, string expected)
    {
        int count = 0;
        int position = 0;
        while ((position = value.IndexOf(expected, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += expected.Length;
        }

        return count;
    }

    /// <summary>
    /// Gets the model-visible scene-update text delivered by the request's runtime-authored synthetic exchanges:
    /// the concatenated tool-result text of every <c>scene_update</c> call the request replays.
    /// </summary>
    private static string GetDeliveredSceneUpdates(IReadOnlyList<ChatMessage> request)
    {
        HashSet<string> deliveryCallIds =
        [
            .. request
                .SelectMany(static message => message.Contents.OfType<FunctionCallContent>())
                .Where(static call => call.Name == SyntheticSceneUpdateExchange.DeliveryToolName)
                .Select(static call => call.CallId),
        ];
        return string.Join(
            "\n",
            request
                .SelectMany(static message => message.Contents.OfType<FunctionResultContent>())
                .Where(result => deliveryCallIds.Contains(result.CallId))
                .Select(static result => result.Result?.ToString() ?? string.Empty));
    }

    /// <summary>Counts the request's runtime-authored synthetic scene-update exchanges.</summary>
    private static int GetSceneUpdateExchangeCount(IReadOnlyList<ChatMessage> request)
        => request
            .SelectMany(static message => message.Contents.OfType<FunctionCallContent>())
            .Count(static call => call.Name == SyntheticSceneUpdateExchange.DeliveryToolName);

    private static IReadOnlyList<string> TimelineValues(TestAgenticMind mind)
        => [.. mind.GetTimelineForTest().Cast<TestObservation>().Select(static observation => observation.Value)];

    /// <summary>Finds the first message index whose contents satisfy the predicate, failing when absent.</summary>
    private static int FindContentMessageIndex(
        IReadOnlyList<ChatMessage> messages,
        Func<AIContent, bool> predicate)
    {
        for (int index = 0; index < messages.Count; index++)
        {
            if (messages[index].Contents.Any(predicate))
            {
                return index;
            }
        }

        throw new Xunit.Sdk.XunitException("Expected a message carrying the described content.");
    }

    /// <summary>
    /// Resolves a category's dump directory inside the transcript-log layout: the override root's single latched
    /// session directory, then the named character's directory, then the dump directory and category — the same
    /// convention as the per-character transcript logs, so both log families share one session directory.
    /// </summary>
    private static string CategoryDumpDirectory(string dumpRoot, string characterId, string category)
        => Path.Combine(
            Assert.Single(Directory.GetDirectories(dumpRoot)),
            characterId,
            DecisionPayloadDumpRecorder.DumpDirectoryName,
            category);

    private static async Task WaitUntilAsync(SceneTree sceneTree, Func<bool> predicate, int maxFrames = 300)
    {
        for (int frame = 0; frame < maxFrames && !predicate(); frame++)
        {
            await TestUtils.WaitForNextFrameAsync(sceneTree);
        }

        Assert.True(predicate(), $"Condition was not met within {maxFrames} frames.");
    }

    private sealed record TestObservation(float Importance, string Value, bool Fresh = false) : AgentObservation
    {
        public override string TypeKey => ObservedSpeech.TypeKeyValue;

        protected override string RenderBody(ICharacter character)
        {
            ArgumentNullException.ThrowIfNull(character);
            return $"- {Value}";
        }

        public override float CalculateImportance(ObservationContext context) => Importance;

        public override bool RequiresFreshTurn(ObservationContext context) => Fresh;
    }

    private sealed record RouteObservation(string Key) : AgentObservation
    {
        public override string TypeKey => Key;

        public override float CalculateImportance(ObservationContext context) => 0f;
    }

    private sealed partial class TestAgenticMind(ICharacter owner) : AgenticMind
    {
        public void ObserveForTest(AgentObservation observation) => Observe(observation);

        public IReadOnlyList<AgentObservation> GetTimelineForTest() => GetObservationTimelineSnapshot();

        public Task DrainPerceptionsForTestAsync() => DrainPerceptionsForTestingAsync();

        public void ReinforceAttentionForTest(string fullId)
            => ReinforceAttention(fullId, 1f, AttentionSettings.Create(1f, 0f, 0.05f, 0.25f));

        protected override ICharacter ResolveOwningCharacter() => owner;
    }

    /// <summary>
    /// Scripted wait decision client: answers both wait-gate questions with a reconfigurable verdict or a typed
    /// failure, recording every evaluation's trigger evidence line.
    /// </summary>
    private sealed class ScriptedWaitDecisionClient(WaitVerdict verdict) : IDecisionClient
    {
        public WaitVerdict Verdict
        {
            get; set;
        } = verdict;

        public DecisionFailure? Failure
        {
            get;
            set;
        }

        public List<DecisionRequest> Requests { get; } = [];

        public Task<DecisionResult> EvaluateAsync(
            DecisionRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Failure is { } failure
                ? throw new DecisionException(failure, "Scripted wait decision failure.")
                : Task.FromResult(ScriptedWaitVerdicts.Answer(request, Verdict));
        }
    }

    private partial class TestVoice : Voice
    {
        public override void Speak(string speech) => base.Speak(speech);

        public void BeginSpeechWindow() => OpenSpeakingWindow();

        public void EndSpeechWindow() => CloseSpeakingWindow();

        public void PublishCompletedSpeech(
            string speech,
            SpeechSegmentMetadata? metadata = null,
            IReadOnlyList<string>? declaredRecipients = null)
            => PublishSpeech(speech, metadata, declaredRecipients);

        public void EmitSpeechStarted(SpeechSegmentMetadata metadata) => RaiseSpeechSegmentStarted(metadata);

        public void EmitSpeechResumed(SpeechSegmentMetadata metadata) => RaiseSpeechResumed(metadata);

        public void EmitSpeechSettlement(SpeechSegmentMetadata metadata, SpeechSegmentSettlementKind kind)
            => RaiseSpeechSegmentSettled(new SpeechSegmentSettlement(metadata, kind));
    }

    /// <summary>
    /// Plain <see cref="TestVoice" /> double without the admission capability whose ordinary
    /// cancellable submission the test controls: the submission is recorded, completes only at the demanded
    /// playback hand-off, and observes caller cancellation — the non-capable owner voice for the ordinary-voice
    /// fallback coverage.
    /// </summary>
    private sealed partial class ControllableFallbackVoice : TestVoice
    {
        private readonly TaskCompletionSource _handOff = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Submissions { get; } = [];

        public TaskCompletionSource SubmissionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CancellationObserved
        {
            get;
            private set;
        }

        public override async ValueTask SpeakCancellableAsync(string speech, CancellationToken cancellationToken = default)
        {
            Submissions.Add(speech);
            OpenSpeakingWindow();
            _ = SubmissionStarted.TrySetResult();
            try
            {
                await _handOff.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved = true;
                CloseSpeakingWindow();
                throw;
            }
        }

        public void CompleteHandOff() => _ = _handOff.TrySetResult();
    }

    /// <summary>
    /// Speech generator whose TTS generation the test controls: each request records its text and completes only
    /// when the held result — or the immediate fallback — releases it.
    /// </summary>
    private sealed partial class SessionSpeechGenerator : SpeechGenerator
    {
        public byte[] NextResult { get; set; } = [];

        public TaskCompletionSource<byte[]>? PendingResult
        {
            get;
            set;
        }

        public int GenerateCallCount
        {
            get;
            private set;
        }

        protected override Task<byte[]> GenerateCore(string text, string? instruction = null)
        {
            _ = instruction;
            GenerateCallCount++;
            return PendingResult?.Task ?? Task.FromResult(NextResult);
        }
    }

    /// <summary>Lip-sync player whose backend inference resolves synchronously without a mesh rig.</summary>
    private sealed partial class StubSessionLipSyncPlayer : LipSyncPlayer
    {
        protected override int BackendSampleRate => 16000;

        protected override void InitialiseBackend()
        {
        }

        protected override LipSyncInferenceResult RunBackendInference(
            AudioStreamWav speech,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new LipSyncInferenceResult([[0f]], ["jawOpen"], 30f);
        }

        protected override void DisposeBackend()
        {
        }
    }

    /// <summary>
    /// <see cref="AIVoice" /> double whose lip-sync preparation is fabricated and whose playback hand-off is
    /// recorded instead of dispatched to real playback, so session tests can count hand-offs without an audio
    /// device or mesh rig.
    /// </summary>
    private sealed partial class SessionAIVoice : AIVoice
    {
        public int HandOffCount
        {
            get;
            private set;
        }

        protected override Task<LipSyncPlayer.PreparedPlayback> PrepareGeneratedSpeechAsync(
            AudioStreamWav speechStream,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new LipSyncPlayer.PreparedPlayback(speechStream, [[0f]], ["jawOpen"], 30f));
        }

        protected override void PlayGeneratedSpeech(LipSyncPlayer.PreparedPlayback preparedPlayback)
        {
            _ = preparedPlayback;
            HandOffCount++;
        }
    }

    /// <summary>Builds a minimal valid PCM-16 mono WAV container around the supplied sample bytes.</summary>
    private static byte[] CreateWaveFileBytes(byte[] data, int sampleRate)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.ASCII, leaveOpen: true);

        int channelCount = 1;
        int bitsPerSample = 16;
        short blockAlign = (short)(channelCount * bitsPerSample / 8);
        int byteRate = sampleRate * blockAlign;

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + data.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channelCount);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write((short)bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(data.Length);
        writer.Write(data);
        writer.Flush();

        return stream.ToArray();
    }

    private sealed partial class CapturingTool : AgentTool
    {
        public CapturingTool()
        {
            ToolName = "capture_context";
            ToolDescription = "Capture the trusted session context.";
        }

        public List<ScenarioContext> CapturedContexts { get; } = [];

        protected override Delegate CreateDelegate() => Capture;

        private ValueTask<AgentToolResult> Capture(ScenarioContext context)
        {
            CapturedContexts.Add(context);
            return ValueTask.FromResult(new AgentToolResult());
        }
    }

    /// <summary>Tool that blocks until cancelled, mirroring an in-flight action at node exit.</summary>
    private sealed partial class BlockingTool : AgentTool
    {
        public const string ToolNameValue = "block_until_exit";

        public BlockingTool()
        {
            ToolName = ToolNameValue;
            ToolDescription = "Block until the session ends.";
        }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ObservedCancellation
        {
            get; private set;
        }

        protected override Delegate CreateDelegate() => Block;

        private async ValueTask<AgentToolResult> Block(ScenarioContext context, CancellationToken cancellationToken)
        {
            _ = Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                ObservedCancellation = true;
                throw;
            }

            return new AgentToolResult();
        }
    }

    /// <summary>
    /// Scripted provider whose client records every request and serves enqueued steps; unscripted requests fail
    /// loudly so unexpected session activity surfaces in assertions.
    /// </summary>
    private sealed partial class ScriptedSessionClientProvider : ClientProvider
    {
        private readonly Queue<Func<CancellationToken, Task<ChatResponse>>> _steps = new();

        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

        public void EnqueueHold(TaskCompletionSource started)
            => EnqueueHoldStep(started);

        public void EnqueueHoldForever()
            => EnqueueHoldStep(null);

        /// <summary>
        /// Enqueues a step that holds its request — ignoring cancellation, so ordinary observation delivery never
        /// disturbs it — until released, then returns one valid call for the supplied tool.
        /// </summary>
        public void EnqueueHoldUntilReleasedCall(
            TaskCompletionSource started,
            TaskCompletionSource release,
            string toolName)
            => EnqueueHoldUntilReleasedCallBatch(
                started,
                release,
                new FunctionCallContent($"call-{Requests.Count + 1}", toolName, new Dictionary<string, object?>()));

        /// <summary>
        /// Enqueues a step that holds its request until released, then returns the supplied complete call batch —
        /// so a fixture can open world state (for example a speaking window) before the batch's tools run.
        /// </summary>
        public void EnqueueHoldUntilReleasedCallBatch(
            TaskCompletionSource started,
            TaskCompletionSource release,
            params FunctionCallContent[] calls)
            => _steps.Enqueue(async cancellationToken =>
            {
                _ = started.TrySetResult();
                _ = cancellationToken;
                await release.Task;
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, calls));
            });

        public void EnqueueCall(string toolName)
            => _steps.Enqueue(cancellationToken => Task.FromResult(new ChatResponse(
                new ChatMessage(
                    ChatRole.Assistant,
                    [new FunctionCallContent($"call-{Requests.Count + 1}", toolName, new Dictionary<string, object?>())]))));

        /// <summary>
        /// Enqueues a step returning one complete multi-call batch — validated whole before any call executes — so
        /// a trailing call can prove the batch's remaining calls are skipped after an invalidation.
        /// </summary>
        public void EnqueueCallBatch(params FunctionCallContent[] calls)
            => _steps.Enqueue(cancellationToken => Task.FromResult(new ChatResponse(
                new ChatMessage(ChatRole.Assistant, calls))));

        public void EnqueueInvalidResponse()
            => _steps.Enqueue(cancellationToken => Task.FromResult(new ChatResponse(
                new ChatMessage(ChatRole.Assistant, "invalid ordinary assistant text"))));

        public bool EndedByCancellation()
            => Volatile.Read(ref _endedByCancellation) != 0;

        public override IChatClient CreateChatClient(string subjectFullId) => new ScriptedClient(this);

        private void EnqueueHoldStep(TaskCompletionSource? started)
        {
            _steps.Enqueue(async cancellationToken =>
            {
                _ = (started?.TrySetResult());
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Volatile.Write(ref _endedByCancellation, 1);
                    throw;
                }

                return new ChatResponse();
            });
        }

        private int _endedByCancellation;

        private sealed class ScriptedClient(ScriptedSessionClientProvider owner) : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                _ = options;
                owner.Requests.Add([.. messages]);
                cancellationToken.ThrowIfCancellationRequested();
                return owner._steps.Count == 0
                    ? throw new InvalidOperationException(
                        "The scripted session client received an unexpected request.")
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

    private sealed class TestCharacter(params IComponent[] components) : ICharacter
    {
        public string Id { get; set; } = "owner";

        public string FullId => $"char:{Id}";

        public IReadOnlyList<IComponent> Components { get; } = components;

        public IReadOnlyList<VisualCue> VisualCues { get; } = [];

        public Transform3D GlobalTransform { get; set; } = Transform3D.Identity;
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        private readonly Lock _lock = new();
        private readonly List<LogEntry> _entries = [];
        private bool _disposed;

        public IReadOnlyList<LogEntry> Entries
        {
            get
            {
                lock (_lock)
                {
                    return [.. _entries];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new RecordingLogger(this);

        public void Dispose() => _disposed = true;

        private void Record(LogLevel level, string message, Exception? exception)
        {
            if (_disposed)
            {
                return;
            }

            lock (_lock)
            {
                _entries.Add(new LogEntry(level, message, exception));
            }
        }

        private sealed class RecordingLogger(RecordingLoggerProvider provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
                => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                _ = eventId;
                provider.Record(logLevel, formatter(state, exception), exception);
            }
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);
    }
}
