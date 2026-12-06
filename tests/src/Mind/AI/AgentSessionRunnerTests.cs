using System.ClientModel;
using System.ClientModel.Primitives;
using AlleyCat.Mind.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AlleyCat.Tests.Mind.AI;

/// <summary>
/// Tests the long-running agent-session protocol — transcript replay, whole-batch validation, ordinary boundary
/// fresh-turn invalidation, transport retry, and contained failure — without a network backend.
/// </summary>
public sealed class AgentSessionRunnerTests
{
    private const string Instructions = "Private test instructions.";

    private const string SpeakToolName = "speak";

    private static readonly IReadOnlyList<TimeSpan> _immediateRetryDelays =
    [
        TimeSpan.FromMilliseconds(1),
        TimeSpan.FromMilliseconds(1),
        TimeSpan.FromMilliseconds(1),
    ];

    private static readonly IInvalidResponseRecoveryPolicy _immediateInvalidResponseRecoveryPolicy =
        new InvalidResponseRecoveryPolicy(InvalidResponseRecoveryPolicy.DefaultConsecutiveFailureBudget, [TimeSpan.Zero]);

    /// <summary>
    /// Every request orders the retained transcript — bootstrap first, accepted exchanges in chronological
    /// order — and renders the materialisation's fresh scene-status suffix last.
    /// </summary>
    [Fact]
    public async Task RunAsync_OrdersBootstrapAndAcceptedTranscriptBeforeTheSceneStatusSuffix()
    {
        using CancellationTokenSource lifetime = new();
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            Respond(CreateCall("speak-replay", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Again" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        // First request: the retained bootstrap followed by the fresh scene-status suffix.
        Assert.Equal(["Bootstrap", "scene:0"], client.Requests[0].Select(Text));
        // Later request: both accepted exchanges replay in chronological order between the bootstrap and the
        // fresh current-scene suffix, which still renders last.
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
            client.Requests[2].Select(static message => message.Role));
        Assert.Equal("scene:2", Text(client.Requests[2][^1]));
        Assert.Empty(context.RetainedDelivery);
        Assert.Equal([0, 1], context.Confirmed);
        Assert.Equal([2], context.Discarded);
    }

    /// <summary>
    /// Delivery marking is irrevocable: a materialisation whose request was invalidated mid-generation
    /// keeps its synthetic exchange retained and its delivery marked, and the replacement materialisation delivers
    /// only its own fresh exchange instead of redelivering the first one.
    /// </summary>
    [Fact]
    public async Task RunAsync_InvalidatedRequest_KeepsItsDeliveryMarkedAndTheReplacementDeliversOnlyNewObservations()
    {
        using CancellationTokenSource lifetime = new();
        var context = new RecordingContextSource { DeliverSyntheticExchange = true };
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedSessionClient client = new(
            HoldUntilCancelledStep(started, cancelled),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.InvalidateForFreshTurn();
        await cancelled.Task;
        await runTask;

        Assert.Equal(2, context.MaterialisationCount);
        // The invalidated request's synthetic delivery stayed delivered, and the replacement delivered its own.
        Assert.True(context.RetainedDelivery.SequenceEqual([0, 1]));
        Assert.Equal([0, 1], context.Discarded);
        // The replacement request carries both retained synthetic exchanges and never repeats the first one's text.
        IReadOnlyList<ChatMessage> replacement = client.Requests[1];
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
            replacement.Select(static message => message.Role));
        FunctionResultContent firstDelivery = Assert.IsType<FunctionResultContent>(
            Assert.Single(replacement[2].Contents));
        FunctionResultContent secondDelivery = Assert.IsType<FunctionResultContent>(
            Assert.Single(replacement[4].Contents));
        Assert.Equal("delivered:0", firstDelivery.Result?.ToString());
        Assert.Equal("delivered:1", secondDelivery.Result?.ToString());
    }

    /// <summary>
    /// Text content alongside valid tool calls is tolerated: the response stays valid, the text is stripped from
    /// the retained exchange, and the stripped text is recorded in the transcript sink as a stripped-text record.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithTextAlongsideCalls_StaysValidStripsTheTextAndRecordsIt()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        ChatMessage textAndCall = new(
            ChatRole.Assistant,
            [
                new TextContent("Some preamble the model emitted"),
                ValidSpeakCall("speak-call", "Hello"),
                new TextReasoningContent("some reasoning"),
            ]);
        ScriptedSessionClient client = new(
            Respond(textAndCall),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        // The cycle was accepted — text alongside calls keeps the response valid.
        MindSessionCycleTranscript accepted = Assert.Single(sink.Records, static cycle =>
            cycle.Outcome == MindTranscriptCycleOutcome.Accepted);
        Assert.Equal(["Some preamble the model emitted"], accepted.StrippedTexts);

        // The retained exchange carries the call and reasoning but no text; the original response still shows it.
        List<ChatMessage> replay = [.. client.Requests[1].Take(client.Requests[1].Count - 1)];
        ChatMessage retained = Assert.Single(replay, static message => message.Role == ChatRole.Assistant);
        Assert.DoesNotContain(retained.Contents, static content => content is TextContent);
        Assert.Contains(retained.Contents, static content => content is TextReasoningContent);
        FunctionCallContent retainedCall = Assert.IsType<FunctionCallContent>(
            Assert.Single(retained.Contents.OfType<FunctionCallContent>()));
        Assert.Equal("speak-call", retainedCall.CallId);
        Assert.NotNull(accepted.Response);
        Assert.Contains(accepted.Response.Messages, static message => message.Text == "Some preamble the model emitted");
    }

    /// <summary>
    /// A response whose only content is text carries no tool call and is invalid: tolerance applies only alongside
    /// calls.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithTextOnlyResponse_RejectsItThroughBoundedRecovery()
    {
        using CancellationTokenSource lifetime = new();
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            Respond(new ChatResponse(new ChatMessage(ChatRole.Assistant, "only text"))),
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal([1], context.Confirmed);
        Assert.Equal([0, 2], context.Discarded);
    }

    /// <summary>Transport retries reuse one immutable logical-request context materialisation.</summary>
    [Fact]
    public async Task RunAsync_TransportRetryReusesOneMaterialisationByteIdentically()
    {
        using CancellationTokenSource lifetime = new();
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            FailStep(new HttpRequestException("reset")),
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            retryDelays: [TimeSpan.Zero],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(2, context.MaterialisationCount);
        Assert.Equal(client.Requests[0].Select(Text), client.Requests[1].Select(Text));
        Assert.Equal([0], context.Confirmed);
        Assert.Equal([1], context.Discarded);
    }

    /// <summary>
    /// The transcript sink observes each resolved cycle without changing runner behaviour: a
    /// transport retry stays inside one cycle record with its annotation and tool result, and a lifetime-interrupted
    /// cycle records its outcome.
    /// </summary>
    [Fact]
    public async Task RunAsync_RecordsEachResolvedCycleThroughTheTranscriptSink()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        ScriptedSessionClient client = new(
            FailStep(new HttpRequestException("reset")),
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            retryDelays: [TimeSpan.Zero],
            transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(2, sink.Records.Count);
        MindSessionCycleTranscript accepted = sink.Records[0];
        Assert.Equal(MindTranscriptCycleOutcome.Accepted, accepted.Outcome);
        Assert.Equal(1, accepted.CycleIndex);
        Assert.Equal(["Bootstrap"], accepted.RequestMessages.Select(Text));
        Assert.NotNull(accepted.Response);
        MindTranscriptToolInvocation invocation = Assert.Single(accepted.ToolInvocations);
        Assert.Equal(SpeakToolName, invocation.ToolName);
        Assert.Equal(MindTranscriptToolInvocationStatus.Completed, invocation.Status);
        Assert.NotNull(invocation.Result);
        Assert.True(accepted.ProviderInteractionStarted);
        Assert.Same(accepted.RequestOptions, sink.Records[1].RequestOptions);
        Assert.Contains(
            accepted.Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.TransportRetry
                && annotation.Message.Contains("HttpRequestException", StringComparison.Ordinal));
        MindSessionCycleTranscript interrupted = sink.Records[1];
        Assert.Equal(MindTranscriptCycleOutcome.Interrupted, interrupted.Outcome);
        Assert.Null(interrupted.Response);
        Assert.True(interrupted.ProviderInteractionStarted);
    }

    /// <summary>
    /// A throwing transcript sink is fully contained: every later cycle still executes — provider requests and tool
    /// invocations alike — and the session ends through its normal quiet cancellation.
    /// </summary>
    [Fact]
    public async Task RunAsync_ThrowingTranscriptSink_NeverPropagatesAndExecutionContinues()
    {
        using CancellationTokenSource lifetime = new();
        List<string> spoken = [];
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            Respond(CreateCall("speak-call-2", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Again" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(spoken.Add)],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            transcriptSink: new ThrowingTranscriptSink());

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(3, client.Requests.Count);
        Assert.Equal(["Hello", "Again"], spoken);
    }

    /// <summary>
    /// Containment holds even when warning emission itself fails: a sink that throws and a logger that throws on the
    /// transcript-containment warning neither break the session loop nor replace its outcome.
    /// </summary>
    [Fact]
    public async Task RunAsync_ThrowingTranscriptSinkAndFailingWarningLogger_StayContained()
    {
        using CancellationTokenSource lifetime = new();
        List<string> spoken = [];
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(spoken.Add)],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            logger: new TranscriptWarningThrowingLogger(),
            transcriptSink: new ThrowingTranscriptSink());

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(["Hello"], spoken);
    }

    /// <summary>
    /// A completed response returned after a fresh-turn invalidation is retained on the transcript for diagnostics —
    /// captured response contents and a stale-discard outcome — while the runtime still discards it whole: the stale
    /// call is never executed and its context is never confirmed.
    /// </summary>
    [Fact]
    public async Task RunAsync_LateInvalidatedResponse_IsRetainedForDiagnosticsAndDiscardedAtRuntime()
    {
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordingTranscriptSink sink = new();
        List<string> spoken = [];
        ScriptedSessionClient client = new(
            HoldUntilReleasedStep(
                started,
                release,
                CreateCall("late", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Never" })),
            Respond(CreateCall("fresh", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(spoken.Add)],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            transcriptSink: sink);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.InvalidateForFreshTurn();
        _ = release.TrySetResult();
        await runTask;

        Assert.Equal(3, sink.Records.Count);
        MindSessionCycleTranscript discarded = sink.Records[0];
        Assert.Equal(MindTranscriptCycleOutcome.DiscardedStaleResponse, discarded.Outcome);
        Assert.True(discarded.ProviderInteractionStarted);
        Assert.Contains(
            discarded.Response!.Messages.SelectMany(static message => message.Contents),
            content => content is FunctionCallContent call && call.CallId == "late");
        Assert.Contains(
            discarded.Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.FreshTurnInvalidation);
        // The runtime effect is unchanged: the stale call never executed and the replacement request ran fresh.
        Assert.DoesNotContain("Never", spoken);
        Assert.Equal(MindTranscriptCycleOutcome.Accepted, sink.Records[1].Outcome);
        Assert.Equal(["Hello"], spoken);
        Assert.Equal(MindTranscriptCycleOutcome.Interrupted, sink.Records[2].Outcome);
    }

    /// <summary>
    /// A completed response returned after node-lifetime cancellation is retained for diagnostics immediately —
    /// before the terminal cancellation check — while cancellation stays terminal: the outcome is interrupted, the
    /// stale call never executes, its context is never confirmed, and no replacement request is issued.
    /// </summary>
    [Fact]
    public async Task RunAsync_LateResponseAfterNodeLifetimeCancellation_IsRetainedForDiagnostics()
    {
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new RecordingContextSource();
        RecordingTranscriptSink sink = new();
        List<string> spoken = [];
        ScriptedSessionClient client = new(
            HoldUntilReleasedStep(
                started,
                release,
                CreateCall("late", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Never" })));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(spoken.Add)],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context,
            transcriptSink: sink);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        lifetime.Cancel();
        _ = release.TrySetResult();
        await runTask;

        MindSessionCycleTranscript interrupted = Assert.Single(sink.Records);
        Assert.Equal(MindTranscriptCycleOutcome.Interrupted, interrupted.Outcome);
        Assert.True(interrupted.ProviderInteractionStarted);
        Assert.Contains(
            interrupted.Response!.Messages.SelectMany(static message => message.Contents),
            content => content is FunctionCallContent call && call.CallId == "late");
        Assert.Empty(spoken);
        _ = Assert.Single(client.Requests);
        Assert.Empty(context.Confirmed);
        Assert.Equal([0], context.Discarded);
    }

    /// <summary>
    /// A tool interrupted by node-lifetime cancellation still records its invocation — captured at start, terminal
    /// status interrupted, no invented delivered result — and the session ends quietly without further provider
    /// requests.
    /// </summary>
    [Fact]
    public async Task RunAsync_NodeLifetimeDuringTool_RecordsInterruptedInvocationWithoutInventingResults()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        ControlledTool tool = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("controlled-call", ControlledTool.ToolName)));
        AgentSessionRunner runner = CreateRunner(
            client,
            [tool.Function],
            [],
            transcriptSink: sink);

        Task runTask = runner.RunAsync(lifetime.Token);
        await tool.Started.Task;
        lifetime.Cancel();
        await runTask;

        MindSessionCycleTranscript interrupted = Assert.Single(sink.Records);
        Assert.Equal(MindTranscriptCycleOutcome.Interrupted, interrupted.Outcome);
        MindTranscriptToolInvocation invocation = Assert.Single(interrupted.ToolInvocations);
        Assert.Equal(MindTranscriptToolInvocationStatus.Interrupted, invocation.Status);
        Assert.Null(invocation.Result);
        Assert.False(tool.Completed);
        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// A cycle cancelled after context materialisation but before the first provider call produces no transcript
    /// record at all: transcript files are gated on reaching provider interaction.
    /// </summary>
    [Fact]
    public async Task RunAsync_CancellationBeforeProviderInteraction_ProducesNoTranscriptRecord()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        LifetimeCancellingContextSource contextSource = new(lifetime);
        ScriptedSessionClient client = new();
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            requestContextSource: contextSource,
            transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        Assert.Empty(sink.Records);
        Assert.Empty(client.Requests);
    }

    /// <summary>
    /// An invalidated tool batch delivers runner-generated canonical cancellation results — captured as the completed
    /// cancelled invocation's result and the skipped invocation's result — never hand-supplied strings.
    /// </summary>
    [Fact]
    public async Task RunAsync_InvalidatedToolBatch_DeliversRunnerGeneratedCanonicalCancellationResults()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        List<string> spoken = [];
        ControlledTool tool = new();
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("first", ControlledTool.ToolName, new Dictionary<string, object?>()),
                new FunctionCallContent(
                    "second",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = "Hello" }),
            ]);
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [tool.Function, CreateSpeakFunction(spoken.Add)],
            [],
            transcriptSink: sink);

        Task runTask = runner.RunAsync(lifetime.Token);
        await tool.Started.Task;
        runner.InvalidateForFreshTurn();
        await runTask;

        Assert.Equal(2, sink.Records.Count);
        MindSessionCycleTranscript accepted = sink.Records[0];
        Assert.Equal(MindTranscriptCycleOutcome.Accepted, accepted.Outcome);
        MindTranscriptToolInvocation cancelled = accepted.ToolInvocations[0];
        Assert.Equal(ControlledTool.ToolName, cancelled.ToolName);
        Assert.Equal(MindTranscriptToolInvocationStatus.Completed, cancelled.Status);
        Assert.Equal(AgentSessionRunner.CancelledActionResult, cancelled.Result);
        MindTranscriptToolInvocation skipped = accepted.ToolInvocations[1];
        Assert.Equal(SpeakToolName, skipped.ToolName);
        Assert.Equal(MindTranscriptToolInvocationStatus.SkippedByInvalidation, skipped.Status);
        Assert.Equal(AgentSessionRunner.CancelledActionResult, skipped.Result);
        Assert.Contains(
            accepted.Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.FreshTurnInvalidation);
        Assert.Empty(spoken);
        Assert.Equal(MindTranscriptCycleOutcome.Interrupted, sink.Records[1].Outcome);
    }

    /// <summary>Invalid responses discard their context snapshots before recovery rematerialises.</summary>
    [Fact]
    public async Task RunAsync_InvalidResponseRematerialisesAndNeverConfirmsTheInvalidSnapshot()
    {
        using CancellationTokenSource lifetime = new();
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            Respond(new ChatResponse(new ChatMessage(ChatRole.Assistant, "not a tool call"))),
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(3, context.MaterialisationCount);
        Assert.Equal([0, 2], context.Discarded);
        Assert.Equal([1], context.Confirmed);
        Assert.Equal("scene:1", Text(client.Requests[1][^1]));
    }

    /// <summary>Fresh replacement discards stale context without fabricating observation text.</summary>
    [Fact]
    public async Task RunAsync_FreshReplacementRematerialisesWithoutObservationText()
    {
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            HoldUntilCancelledStep(started, cancelled),
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.InvalidateForFreshTurn();
        await cancelled.Task;
        await runTask;

        Assert.Equal([0, 2], context.Discarded);
        Assert.Equal([1], context.Confirmed);
        Assert.Equal(["Bootstrap", "scene:1"], client.Requests[1].Select(Text));
    }

    /// <summary>Stale provider output has no tool or request-context acceptance effect.</summary>
    [Fact]
    public async Task RunAsync_StaleResponseIsDiscardedWithoutConfirmationOrToolEffect()
    {
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> spoken = [];
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            HoldUntilReleasedStep(
                started,
                release,
                CreateCall("late", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Never" })),
            Respond(CreateCall("fresh", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(spoken.Add)],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.InvalidateForFreshTurn();
        _ = release.TrySetResult();
        await runTask;

        Assert.Equal(["Hello"], spoken);
        Assert.Equal([0, 2], context.Discarded);
        Assert.Equal([1], context.Confirmed);
    }

    /// <summary>Invalid tool responses cause neither tool effects nor request-context confirmation.</summary>
    [Fact]
    public async Task RunAsync_InvalidToolShapeHasNoEffectOrConfirmation()
    {
        using CancellationTokenSource lifetime = new();
        List<string> spoken = [];
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            Respond(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ordinary text"))),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(spoken.Add)],
            [],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        Assert.Empty(spoken);
        Assert.Empty(context.Confirmed);
        Assert.Equal([0, 1], context.Discarded);
    }

    /// <summary>Fresh batch cancellation preserves the canonical result protocol and accepted context.</summary>
    [Fact]
    public async Task RunAsync_FreshInvalidationSkipsRemainingValidatedCallsWithCanonicalResults()
    {
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AIFunction first = AIFunctionFactory.Create(async (CancellationToken cancellationToken) =>
        {
            _ = started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return "unreachable";
        }, "first");
        bool secondCalled = false;
        AIFunction second = AIFunctionFactory.Create(() =>
        {
            secondCalled = true;
            return "unreachable";
        }, "second");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("first-call", "first", new Dictionary<string, object?>()),
                new FunctionCallContent("second-call", "second", new Dictionary<string, object?>()),
            ]);
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(Respond(batch), EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [first, second],
            [],
            requestContextSource: context);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.InvalidateForFreshTurn();
        await runTask;

        Assert.False(secondCalled);
        ChatMessage replay = client.Requests[1][^2];
        Assert.Equal(ChatRole.Tool, replay.Role);
        Assert.All(replay.Contents.OfType<FunctionResultContent>(), result =>
            Assert.Equal("The action was cancelled before it completed.", result.Result?.ToString()));
        Assert.Equal([0], context.Confirmed);
        Assert.Equal([1], context.Discarded);
    }

    /// <summary>Continuation presentation settles only on a locally accepted provider response.</summary>
    [Fact]
    public async Task RunAsync_ValidResponseSettlesPresentedContinuationOnlyAfterAcceptance()
    {
        using CancellationTokenSource lifetime = new();
        var context = new ContinuationContextSource();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        Assert.True(context.Presented);
        Assert.True(context.Settled);
        Assert.Equal(1, context.ConfirmCount);
        Assert.Equal(1, context.DiscardCount);
    }

    /// <summary>
    /// Every request replays the complete ordered transcript and carries the strict tool-only options: required
    /// tool mode without a named function, no response format, and exactly the production tool inventory.
    /// </summary>
    /// <summary>Registration cancels active generation and holds its replacement behind the owned lease.</summary>
    /// <summary>Continuation presentation settles only on a locally accepted provider response.</summary>
    [Fact]
    public async Task RunAsync_ReplaysCompleteOrderedTranscriptWithToolOnlyOptionsOnEveryRequest()
    {
        ChatMessage runInput = new(ChatRole.User, "Begin. Participate in the scene using the available tools.");
        ChatMessage speakResponse = CreateCall(
            "speak-call",
            SpeakToolName,
            new Dictionary<string, object?> { ["speech"] = "Hello" });
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(speakResponse),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(speech.Add)], [runInput]);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Hello"], speech);
        Assert.Equal(2, client.Requests.Count);
        foreach (ChatOptions options in client.Options)
        {
            Assert.Equal(Instructions, options.Instructions);
            RequiredChatToolMode toolMode = Assert.IsType<RequiredChatToolMode>(options.ToolMode);
            Assert.Null(toolMode.RequiredFunctionName);
            // Responses may always carry multiple tool calls.
            Assert.True(options.AllowMultipleToolCalls);
            Assert.Null(options.ResponseFormat);
            // No synthetic end-turn route exists in the session inventory.
            Assert.Equal(
                [SpeakToolName],
                options.Tools!.Cast<AIFunction>().Select(tool => tool.Name));
        }

        Assert.Single(client.Requests[0], runInput);
        IReadOnlyList<ChatMessage> replay = client.Requests[1];
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool], replay.Select(message => message.Role));
        Assert.Same(runInput, replay[0]);
        Assert.Same(speakResponse, replay[1]);
        FunctionResultContent result = Assert.IsType<FunctionResultContent>(Assert.Single(replay[2].Contents));
        Assert.Equal("speak-call", result.CallId);
        Assert.Equal("Spoken.", result.Result?.ToString());
    }

    /// <summary>
    /// A long session with many completed speak and wait batches keeps every accepted exchange visible in every
    /// later request as the NPC's own action record — the whole exchange, with no partial removal.
    /// </summary>
    [Fact]
    public async Task RunAsync_EveryAcceptedExchangeIsRetainedInLaterRequests()
    {
        const string waitToolName = "wait";
        using CancellationTokenSource lifetime = new();
        List<string> speech = [];
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-1", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "One" })),
            Respond(CreateCall("wait-1", waitToolName)),
            Respond(CreateCall("speak-2", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Two" })),
            Respond(CreateCall("wait-2", waitToolName)),
            Respond(CreateCall("speak-3", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Three" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [
                CreateSpeakFunction(speech.Add),
                CreateInstantFunction(waitToolName),
            ],
            [new ChatMessage(ChatRole.User, "Bootstrap")]);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["One", "Two", "Three"], speech);
        Assert.Equal(6, client.Requests.Count);
        // The final request replays the bootstrap plus all five settled exchanges — three speak and two wait — as
        // assistant/tool pairs in acceptance order, followed only by the fresh suffix.
        IReadOnlyList<ChatMessage> finalRequest = client.Requests[^1];
        Assert.Equal(
            [
                ChatRole.User, ChatRole.Assistant, ChatRole.Tool,
                ChatRole.Assistant, ChatRole.Tool,
                ChatRole.Assistant, ChatRole.Tool,
                ChatRole.Assistant, ChatRole.Tool,
                ChatRole.Assistant, ChatRole.Tool,
            ],
            finalRequest.Select(static message => message.Role));
        Assert.Equal("Bootstrap", Text(finalRequest[0]));
        string[] retainedCallIds =
        [
            .. finalRequest
                .Where(static message => message.Role == ChatRole.Assistant)
                .SelectMany(static message => message.Contents)
                .OfType<FunctionCallContent>()
                .Select(static call => call.CallId),
        ];
        Assert.Equal(["speak-1", "wait-1", "speak-2", "wait-2", "speak-3"], retainedCallIds);
    }

    /// <summary>
    /// A batch mixing a speak call with an ordinary tool call is retained whole: the assistant batch and every tool result
    /// stay in the next request, with no partial removal and no orphaned call or result.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithSpeechAndOrdinaryToolBatch_RetainsTheWholeExchange()
    {
        const string ordinaryToolName = "ordinary_action";
        using CancellationTokenSource lifetime = new();
        List<string> speech = [];
        var context = new RecordingContextSource();
        ChatMessage mixedBatch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Kept" }),
                new FunctionCallContent("ordinary-call", ordinaryToolName, new Dictionary<string, object?>()),
            ]);
        ScriptedSessionClient client = new(
            Respond(mixedBatch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [
                CreateSpeakFunction(speech.Add),
                CreateInstantFunction(ordinaryToolName),
            ],
            [new ChatMessage(ChatRole.User, "Bootstrap")]);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Kept"], speech);
        Assert.Equal(2, client.Requests.Count);
        IReadOnlyList<ChatMessage> replay = client.Requests[1];
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            replay.Select(message => message.Role));
        Assert.Same(mixedBatch, replay[1]);
        FunctionResultContent[] results = [.. replay[2].Contents.OfType<FunctionResultContent>()];
        Assert.Equal(["speak-call", "ordinary-call"], results.Select(result => result.CallId));
        Assert.Equal("Spoken.", results[0].Result?.ToString());
    }

    /// <summary>
    /// Session-wide call-ID validation spans real and synthetic exchanges: a call ID consumed by a retained
    /// exchange is rejected as a duplicate, with the invalid replay leaving no tool effect.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithCallIDReplayedFromRetainedExchange_RejectsItAsDuplicate()
    {
        using CancellationTokenSource lifetime = new();
        List<string> speech = [];
        ScriptedSessionClient client = new(
            Respond(CreateCall("dup", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "First" })),
            Respond(CreateCall("dup", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Replay" })),
            Respond(CreateCall("fresh", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Fresh" })),
            EndQuietly(lifetime));
        var context = new RecordingContextSource();
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        // The replayed duplicate never executed; only the first and the fresh follow-up did.
        Assert.Equal(["First", "Fresh"], speech);
        Assert.Equal(4, client.Requests.Count);
        Assert.Equal([0, 2], context.Confirmed);
        Assert.Equal([1, 3], context.Discarded);
        // Every accepted exchange stays retained: the final request replays the bootstrap, both accepted speak
        // exchanges, the first materialisation's synthetic delivery, and the fresh suffix.
        Assert.Equal(
            [
                ChatRole.User,
                ChatRole.Assistant, ChatRole.Tool,
                ChatRole.Assistant, ChatRole.Tool,
                ChatRole.User,
            ],
            client.Requests[3].Select(static message => message.Role));
    }

    /// <summary>
    /// A runtime-delivered synthetic ID is consumed session-wide: replaying it for an otherwise valid production
    /// call rejects before effects and never becomes a retained model exchange.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithReplayedSyntheticCallID_RejectsBeforeEffectsAndRetainsOnlyValidExchanges()
    {
        using CancellationTokenSource lifetime = new();
        List<string> speech = [];
        RecordingTranscriptSink sink = new();
        // Use the runtime-context fixture's actual delivery, not a formatter-derived rejection oracle.
        RecordingContextSource deliverySource = new()
        {
            DeliverSyntheticExchange = true,
        };
        AgentRequestContext delivery = await deliverySource.MaterialiseAsync(lifetime.Token);
        RetainingContextSource context = new(delivery.TranscriptMessages);
        const string consumedID = "runtime-scene-update-1";
        ScriptedSessionClient client = new(
            Respond(CreateCall("first", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "First" })),
            Respond(CreateCall(consumedID, SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Replay" })),
            Respond(CreateCall("fresh", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Fresh" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client, [CreateSpeakFunction(speech.Add)], [new ChatMessage(ChatRole.User, "Bootstrap")],
            requestContextSource: context, transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(1, context.RetainedCount);
        Assert.Equal(4, client.Requests.Count);
        // Independently establish that the exact replayed ID was delivered and retained before the replay request.
        foreach (IReadOnlyList<ChatMessage> request in client.Requests)
        {
            FunctionCallContent synthetic = Assert.Single(request.SelectMany(message => message.Contents)
                .OfType<FunctionCallContent>(), call => call.Name == "scene_update");
            Assert.Equal(consumedID, synthetic.CallId);
            FunctionResultContent result = Assert.Single(request.SelectMany(message => message.Contents)
                .OfType<FunctionResultContent>(), content => content.CallId == consumedID);
            Assert.Equal("delivered:0", result.Result);
        }

        Assert.Equal(["First", "Fresh"], speech);
        Assert.Contains(sink.Records[1].Annotations, annotation =>
            annotation.Kind == MindTranscriptAnnotationKind.InvalidResponseRecovery
            && annotation.Message.Contains($"call ID '{consumedID}' was reused", StringComparison.Ordinal));
        Assert.Equal(["first", "fresh"], client.Requests[3].SelectMany(message => message.Contents)
            .OfType<FunctionCallContent>().Where(call => call.Name == SpeakToolName).Select(call => call.CallId));
        Assert.Equal([consumedID, "first", "fresh"], client.Requests[3].SelectMany(message => message.Contents)
            .OfType<FunctionResultContent>().Select(result => result.CallId));
    }

    /// <summary>
    /// Exact transport retries keep reusing the frozen request byte-identically, and the settled exchange is
    /// retained afterwards.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithSettledTool_TransportRetryReusesFrozenRequestAndRetainsTheExchange()
    {
        using CancellationTokenSource lifetime = new();
        var context = new RecordingContextSource();
        ScriptedSessionClient client = new(
            FailStep(new HttpRequestException("reset")),
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Bootstrap")],
            retryDelays: [TimeSpan.Zero],
            requestContextSource: context);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(2, context.MaterialisationCount);
        Assert.Equal(client.Requests[0].Select(Text), client.Requests[1].Select(Text));
        Assert.Equal([0], context.Confirmed);
        Assert.Equal([1], context.Discarded);
        // After the retried response's exchange settled, it stays retained in the next request.
        Assert.Equal(3, client.Requests.Count);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User],
            client.Requests[2].Select(static message => message.Role));
    }

    /// <summary>
    /// A fresh-turn invalidation during a tool call skips the batch canonically, and the stale exchange stays
    /// retained in the replacement request with its assistant call and canonical cancellation results.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringToolCall_RetainsTheSkippedExchangeInTheReplacement()
    {
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource toolStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AIFunction holding = AgentSessionPhasePolicy.AdmissionArbitration.Bind(
            AIFunctionFactory.Create(
                async (string speech, CancellationToken cancellationToken) =>
                {
                    _ = toolStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return "unreachable";
                },
                SpeakToolName,
                "Speak aloud."));
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Stale" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [holding], []);

        Task runTask = runner.RunAsync(lifetime.Token);
        await toolStarted.Task;
        runner.InvalidateForFreshTurn();
        await runTask;

        Assert.Equal(2, client.Requests.Count);
        // The replacement request retains the stale exchange whole: the assistant call plus the canonical
        // cancellation result composed for its skipped call.
        Assert.Equal(
            [ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(static message => message.Role));
    }

    /// <summary>
    /// A valid multi-call batch executes serially in provider order, and the request always allows
    /// multiple tool calls.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithMultiCallBatch_ExecutesAllConfiguredActionsInOrder()
    {
        List<string> actions = [];
        AIFunction first = AIFunctionFactory.Create(() => actions.Add("first"), "first_action");
        AIFunction second = AIFunctionFactory.Create(
            (int count) => actions.Add($"second:{count}"),
            "second_action");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("first-call", "first_action", new Dictionary<string, object?>()),
                new FunctionCallContent(
                    "second-call",
                    "second_action",
                    new Dictionary<string, object?> { ["count"] = 2 }),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [first, second],
            []);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["first", "second:2"], actions);
        Assert.All(client.Options, options => Assert.True(options.AllowMultipleToolCalls));
        Assert.Equal(2, client.Requests.Count);
    }

    /// <summary>
    /// The session is long-running: repeated valid batches never hit a model-request or action bound.
    /// </summary>
    /// <summary>Foreign and insufficient completions leave an expectation's gate held.</summary>
    [Fact]
    public async Task RunAsync_WithRepeatedValidBatches_RunsIndefinitelyWithoutRequestBound()
    {
        const int rounds = 6;
        int invocationCount = 0;
        CancellationTokenSource lifetime = new();
        List<Func<CancellationToken, Task<ChatResponse>>> steps =
        [
            .. Enumerable.Range(0, rounds).Select(index => Respond(
                CreateCall(
                    $"round-{index}",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = $"Line {index}" }))),
            EndQuietly(lifetime),
        ];
        ScriptedSessionClient client = new([.. steps]);
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => invocationCount++)], []);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(rounds, invocationCount);
        Assert.Equal(rounds + 1, client.Requests.Count);
    }

    /// <summary>
    /// Invalid output is rejected as a whole before any valid-looking call can cause effects. Consecutive invalid
    /// responses exhaust the bounded recovery budget without appending model-visible protocol entries.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidResponses))]
    public async Task RunAsync_WithInvalidResponse_ExhaustsRecoveryWithoutEffects(ChatResponse response)
    {
        int invocationCount = 0;
        ScriptedSessionClient client = new(Respond(response), Respond(response), Respond(response));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => invocationCount++)], []);

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.Contains("invalid response recovery budget", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, invocationCount);
        Assert.Equal(3, client.Requests.Count);
    }

    /// <summary>
    /// Each invalid-response validation branch rejects with its own specific diagnostic reason instead of the
    /// generic invalid-shape sentence: the reason reaches the rejected cycle's recovery annotation,
    /// names the parsed content that failed, and derives only from the parsed response.
    /// </summary>
    [Theory]
    [MemberData(nameof(BranchSpecificRejections))]
    public async Task RunAsync_WithInvalidResponse_RecordsItsBranchSpecificReason(
        ChatResponse response,
        string expectedReasonFragment)
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        ScriptedSessionClient client = new(
            Respond(response),
            Respond(CreateCall("valid-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        MindTranscriptAnnotation recovery = Assert.Single(
            sink.Records[0].Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.InvalidResponseRecovery
                && annotation.Message.StartsWith("Invalid response shape discarded", StringComparison.Ordinal));
        Assert.Contains(expectedReasonFragment, recovery.Message, StringComparison.Ordinal);
        Assert.StartsWith(
            "Invalid response shape discarded (The agent session rejected the response at request 1 because ",
            recovery.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("received an invalid response shape", recovery.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A call ID reused from an earlier accepted exchange rejects with its branch-specific reason on the later
    /// cycle's recovery annotation.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithReusedCallID_AnnotatesTheRejectionWithTheReusedReason()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("accepted-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "First" })),
            Respond(CreateCall("accepted-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Second" })),
            Respond(CreateCall("fresh-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Third" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], [], transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        Assert.Contains(
            sink.Records[1].Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.InvalidResponseRecovery
                && annotation.Message.Contains(
                    "was reused from an earlier accepted exchange",
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// The terminal exhaustion outcome carries both the exhaustion state and the branch-specific reason of the
    /// final rejection.
    /// </summary>
    [Fact]
    public async Task RunAsync_ExhaustedRecovery_CarriesTheFinalBranchReasonInItsTerminalOutcome()
    {
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(Respond(invalid), Respond(invalid), Respond(invalid));
        RecordingTranscriptSink sink = new();
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], [], transcriptSink: sink);

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.Contains("exhausted its invalid response recovery budget", error.Message, StringComparison.Ordinal);
        Assert.Contains("3 consecutive invalid response shapes", error.Message, StringComparison.Ordinal);
        Assert.Contains(
            "Final rejection: The agent session rejected the response at request 3 because the response carried no "
            + "function calls.",
            error.Message,
            StringComparison.Ordinal);
        MindSessionCycleTranscript exhausted = sink.Records[^1];
        Assert.Equal(MindTranscriptCycleOutcome.RecoveryExhausted, exhausted.Outcome);
        Assert.Contains("Final rejection:", exhausted.OutcomeDetail, StringComparison.Ordinal);
    }

    /// <summary>
    /// Argument-schema mismatch diagnostics identify the failing property path — including nested object and array
    /// item paths — together with the expected constraint, without copying argument values.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithSchemaMismatchedArguments_IdentifiesNestedPropertyPathsAndExpectedConstraints()
    {
        using CancellationTokenSource lifetime = new();
        RecordingTranscriptSink sink = new();
        AIFunction parameterised = AIFunctionFactory.Create(
            (string speech, Dictionary<string, object?>? options = null, IReadOnlyList<string>? tags = null) => "done",
            "parameterised");
        ChatMessage nestedObject = new(
            ChatRole.Assistant,
            [new FunctionCallContent("nested-call", "parameterised", new Dictionary<string, object?>
            {
                ["speech"] = "Hi",
                ["options"] = 42,
            })]);
        ChatMessage arrayItem = new(
            ChatRole.Assistant,
            [new FunctionCallContent("array-call", "parameterised", new Dictionary<string, object?>
            {
                ["speech"] = "Hi",
                ["tags"] = new List<object?> { "ok", 42 },
            })]);
        ScriptedSessionClient client = new(
            Respond(nestedObject),
            Respond(arrayItem),
            Respond(CreateCall("valid-call", "parameterised", new Dictionary<string, object?> { ["speech"] = "Hi" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [parameterised], [], transcriptSink: sink);

        await runner.RunAsync(lifetime.Token);

        Assert.Contains(
            sink.Records[0].Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.InvalidResponseRecovery
                && annotation.Message.Contains("arguments.options:", StringComparison.Ordinal)
                && annotation.Message.Contains("expected", StringComparison.Ordinal)
                && annotation.Message.Contains("'object'", StringComparison.Ordinal));
        Assert.Contains(
            sink.Records[1].Annotations,
            annotation => annotation.Kind == MindTranscriptAnnotationKind.InvalidResponseRecovery
                && annotation.Message.Contains(
                    "arguments.tags[1]: expected one of the types 'string', 'null' but the parsed value is of "
                    + "kind 'Number'",
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// A malformed response is discarded and a later valid response resumes the same session without replaying any
    /// assistant content or tool effects from the rejected batch.
    /// </summary>
    /// <summary>Each independently awaited continuation must settle before replacement generation resumes.</summary>
    [Fact]
    public async Task RunAsync_WithInvalidThenValidResponse_ContinuesWithoutInvalidBatchEffects()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ordinary text"))),
            Respond(CreateCall("valid-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Hello"], speech);
        Assert.Equal(3, client.Requests.Count);
        Assert.Single(client.Requests[1], client.Requests[0][0]);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[2].Select(message => message.Role));
    }

    /// <summary>
    /// A fully valid response resets the consecutive-invalid streak, so separated malformed batches do not combine
    /// into an exhausted recovery budget.
    /// </summary>
    /// <summary>A newer keyed projection replaces the still-mutable request input instead of appending to it.</summary>
    [Fact]
    public async Task RunAsync_WithValidResponseBetweenInvalidBatches_ResetsRecoveryStreak()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(
            Respond(invalid),
            Respond(invalid),
            Respond(CreateCall("first-valid", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "First" })),
            Respond(invalid),
            Respond(invalid),
            Respond(CreateCall("second-valid", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Second" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(speech.Add)], []);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["First", "Second"], speech);
        Assert.Equal(7, client.Requests.Count);
    }

    /// <summary>
    /// A bounded run of malformed batches ends through the contained session failure after the established three
    /// consecutive invalid-response limit.
    /// </summary>
    /// <summary>Equal and older keyed projections cannot overwrite the latest mutable input.</summary>
    [Fact]
    public async Task RunAsync_WithConsecutiveInvalidResponses_ExhaustsRecoveryBudget()
    {
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(Respond(invalid), Respond(invalid), Respond(invalid));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.Contains("3 consecutive invalid response shapes", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, client.Requests.Count);
    }

    /// <summary>
    /// The malformed-response budget is supplied by its own policy, rather than inheriting the transport retry
    /// count or its delays.
    /// </summary>
    /// <summary>Invalidation that linearises during validation wins over the stale assistant append.</summary>
    [Fact]
    public async Task RunAsync_WithConfiguredInvalidResponseRecoveryPolicy_UsesIndependentBudget()
    {
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(Respond(invalid), Respond(invalid));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            retryDelays: _immediateRetryDelays,
            invalidResponseRecoveryPolicy: new InvalidResponseRecoveryPolicy(2, [TimeSpan.Zero]));

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.Contains("2 consecutive invalid response shapes", error.Message, StringComparison.Ordinal);
        Assert.Equal(2, client.Requests.Count);
    }

    /// <summary>
    /// Call-ID validation is transactional: a duplicate ID in a rejected batch does not reserve either ID for the
    /// valid response that follows it.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithInvalidDuplicateCallIDs_DoesNotConsumeBatchIDs()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [
                    ValidSpeakCall("reusable-call", "Must not run"),
                    ValidSpeakCall("reusable-call", "Also must not run"),
                ]))),
            Respond(CreateCall(
                "reusable-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Runs once" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(speech.Add)], []);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Runs once"], speech);
        Assert.Equal(3, client.Requests.Count);
    }

    /// <summary>
    /// Arguments that fail the tool's JSON schema — wrong types and missing required parameters — are rejected
    /// before execution like any other invalid response shape.
    /// </summary>
    [Theory]
    [MemberData(nameof(SchemaMismatchedArguments))]
    public async Task RunAsync_WithSchemaMismatchedArguments_RejectsWholeBatchWithoutEffects(
        IDictionary<string, object?> arguments)
    {
        int invocationCount = 0;
        ChatMessage response = CreateCall("schema-call", SpeakToolName, arguments);
        ScriptedSessionClient client = new(Respond(response), Respond(response), Respond(response));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => invocationCount++)], []);

        _ = await Assert.ThrowsAsync<AgentSessionException>(() => runner.RunAsync(CancellationToken.None));

        Assert.Equal(0, invocationCount);
        Assert.Equal(3, client.Requests.Count);
    }

    /// <summary>
    /// Reasoning content before a valid call is tolerated and skipped during validation, while remaining transient
    /// session protocol rather than player-visible text.
    /// </summary>
    /// <summary>Abandonment releases only its lease and does not invent model-facing input.</summary>
    [Fact]
    public async Task RunAsync_WithReasoningBeforeCall_ToleratesReasoningAndExecutesTheCall()
    {
        List<string> speech = [];
        ChatMessage reasoningResponse = new(
            ChatRole.Assistant,
            [
                new TextReasoningContent("private reasoning"),
                new FunctionCallContent(
                    "speak-call",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = "Hello" }),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(reasoningResponse),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(speech.Add)], []);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Hello"], speech);
        Assert.Equal(2, client.Requests.Count);
        // The reasoning is replayed inside the assistant message — never as ordinary assistant text.
        Assert.Equal(
            [ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(message => message.Role));
        Assert.Same(reasoningResponse, client.Requests[1][0]);
        Assert.All(
            client.Requests[1],
            message => Assert.DoesNotContain("private reasoning", message.Text, StringComparison.Ordinal));
    }

    /// <summary>
    /// Reasoning text is logged at trace level only when the trace level is enabled and the dedicated
    /// <c>enableReasoningLogging</c> control is on.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithReasoningContent_LogsReasoningAtTraceLevelOnlyWhenEnabled()
    {
        const string reasoning = "private reasoning";
        ChatResponse response = new(new ChatMessage(
            ChatRole.Assistant,
            [
                new TextReasoningContent(reasoning),
                new FunctionCallContent(
                    "speak-call",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = "Hello" }),
            ]));

        CapturingLoggerFactory traceFactory = new(LogLevel.Trace);
        await RunQuietSessionAsync(response, traceFactory.CreateLogger("test"), enableReasoningLogging: true);
        Assert.Contains(traceFactory.Entries, entry =>
            entry.Level == LogLevel.Trace
            && entry.Message.Contains($"Reasoning: {reasoning}", StringComparison.Ordinal));

        CapturingLoggerFactory traceDisabledFactory = new(LogLevel.Trace);
        await RunQuietSessionAsync(response, traceDisabledFactory.CreateLogger("test"), enableReasoningLogging: false);
        Assert.DoesNotContain(traceDisabledFactory.Entries, entry =>
            entry.Message.Contains("Reasoning:", StringComparison.Ordinal));

        CapturingLoggerFactory infoFactory = new(LogLevel.Information);
        await RunQuietSessionAsync(response, infoFactory.CreateLogger("test"), enableReasoningLogging: true);
        Assert.DoesNotContain(infoFactory.Entries, entry =>
            entry.Message.Contains("Reasoning:", StringComparison.Ordinal));

        return;

        static async Task RunQuietSessionAsync(
            ChatResponse scripted,
            ILogger logger,
            bool enableReasoningLogging)
        {
            CancellationTokenSource lifetime = new();
            ScriptedSessionClient client = new(
                Respond(scripted),
                EndQuietly(lifetime));
            AgentSessionRunner runner = CreateRunner(
                client,
                [CreateSpeakFunction(_ => { })],
                [],
                logger: logger,
                enableReasoningLogging: enableReasoningLogging);
            await runner.RunAsync(lifetime.Token);
        }
    }

    /// <summary>
    /// Model calls may omit optional tool arguments: a defaulted parameter stays optional for validation and
    /// empty arguments execute the tool.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithOmittedOptionalArguments_ExecutesTheTool()
    {
        List<float?> received = [];
        AIFunction optional = AIFunctionFactory.Create(
            (float? seconds = null) =>
            {
                received.Add(seconds);
                return "waited";
            },
            "wait");
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("optional-call", "wait")),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [optional], []);

        await runner.RunAsync(lifetime.Token);

        // Whole-batch schema validation accepts the empty argument set, and the tool binds the default.
        Assert.Equal([null], received);
        Assert.Equal(2, client.Requests.Count);
    }

    /// <summary>
    /// Call identifiers remain unique across the complete session: a repeated identifier on a later response is
    /// rejected while earlier effects stay committed.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithCallIDRepeatedOnLaterResponse_RejectsWithoutSecondEffect()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall(
                "repeated-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "First" })),
            Respond(CreateCall(
                "repeated-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Second" })),
            Respond(CreateCall(
                "repeated-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Second" })),
            Respond(CreateCall(
                "repeated-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Second" })));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(speech.Add)], []);

        _ = await Assert.ThrowsAsync<AgentSessionException>(() => runner.RunAsync(lifetime.Token));

        Assert.Equal(["First"], speech);
        Assert.Equal(4, client.Requests.Count);
    }

    /// <summary>
    /// A throwing tool surfaces its error through the tool result so the agent decides whether and how to retry;
    /// the session itself continues.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenToolThrows_SurfacesErrorThroughToolResultAndContinues()
    {
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall(
                "failing-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [AgentSessionPhasePolicy.AdmissionArbitration.Bind(AIFunctionFactory.Create(ThrowingSpeak, SpeakToolName))],
            []);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(2, client.Requests.Count);
        FunctionResultContent result = Assert.IsType<FunctionResultContent>(
            Assert.Single(client.Requests[1][1].Contents));
        Assert.Equal("failing-call", result.CallId);
        Assert.Equal("The action failed: Sensitive tool detail: Hello", result.Result?.ToString());
    }

    /// <summary>
    /// A fresh observation during model generation cancels the in-flight request, discards partial assistant
    /// output and resumes with a fresh request replaying the complete
    /// transcript.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringGeneration_CancelsRequestDiscardsPartialsAndRematerialisesContext()
    {
        List<string> speech = [];
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            HoldUntilCancelledStep(requestStarted),
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await requestStarted.Task;
        runner.InvalidateForFreshTurn();
        await runTask;

        Assert.Equal(["Hello"], speech);
        Assert.Equal(3, client.Requests.Count);
        // The fresh request carries no fabricated event text; its context is rematerialised by the caller.
        Assert.Equal([ChatRole.User], client.Requests[1].Select(message => message.Role));
        Assert.Equal("Run input.", client.Requests[1][0].Text);
        // The final request replays the complete transcript including the post-interruption exchange.
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[2].Select(message => message.Role));
    }

    /// <summary>
    /// A non-cooperative provider that returns a valid-looking response after its generation was invalidated has
    /// that late response discarded whole: it is never validated or executed, and the fresh request carries only
    /// rematerialised canonical context.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringGeneration_DiscardsAResponseReturnedAfterCancellation()
    {
        List<string> speech = [];
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            HoldUntilReleasedStep(
                requestStarted,
                releaseGeneration,
                CreateCall("late-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Never runs" })),
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await requestStarted.Task;
        runner.InvalidateForFreshTurn();
        _ = releaseGeneration.TrySetResult();
        await runTask;

        Assert.Equal(["Hello"], speech);
        Assert.Equal(3, client.Requests.Count);
        Assert.Equal(["Run input."], client.Requests[1].Select(message => message.Text));
    }

    /// <summary>
    /// A provider which returns malformed output despite a fresh-turn phase cancellation cannot convert the
    /// invalidated generation into an invalid-response recovery request.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_WhenCancelledGenerationReturnsInvalidResponse_DiscardsItBeforeRecovery()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        AgentSessionRunner? runner = null;
        ScriptedSessionClient client = new(
            _ =>
            {
                runner!.InvalidateForFreshTurn();
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ordinary text")));
            },
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Hello"], speech);
        Assert.Equal(3, client.Requests.Count);
        Assert.Equal(["Run input."], client.Requests[1].Select(message => message.Text));
    }

    /// <summary>
    /// Fresh invalidation during the first call of a validated multi-call batch cancels that call co-operatively,
    /// never invokes the remaining calls, and appends the complete assistant exchange with exactly one
    /// protocol-valid result per call ID — every result without a natural outcome carries the canonical
    /// cancellation wording — followed by one payload-free replacement request.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringFirstCallOfMultiCallBatch_CancelsCallSkipsRemainingAndSynthesisesOneResultPerCallID()
    {
        List<string> actions = [];
        ControlledTool controlled = new();
        AIFunction second = AIFunctionFactory.Create(() => actions.Add("second"), "second_action");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("first-call", ControlledTool.ToolName, new Dictionary<string, object?>()),
                new FunctionCallContent("second-call", "second_action", new Dictionary<string, object?>()),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [controlled.Function, second],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await controlled.Started.Task;
        runner.InvalidateForFreshTurn();
        await runTask;

        Assert.Empty(actions);
        Assert.False(controlled.Completed, "The active call must be cancelled co-operatively.");
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(message => message.Role));
        FunctionResultContent firstResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[0]);
        FunctionResultContent secondResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[1]);
        Assert.Equal("first-call", firstResult.CallId);
        Assert.Equal("second-call", secondResult.CallId);
        Assert.Equal("The action was cancelled before it completed.", firstResult.Result?.ToString());
        Assert.Equal("The action was cancelled before it completed.", secondResult.Result?.ToString());
    }

    /// <summary>
    /// Fresh invalidation landing in the inter-call gap — after the active call completed but before the runner
    /// started the next — never starts the remaining stale call.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_InTheInterCallGap_NeverStartsTheNextCall()
    {
        List<string> actions = [];
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AIFunction first = AIFunctionFactory.Create(
            async () =>
            {
                _ = firstStarted.TrySetResult();
                await releaseFirst.Task;
                return "first natural result";
            },
            "first_action");
        AIFunction second = AIFunctionFactory.Create(() => actions.Add("second"), "second_action");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("first-call", "first_action", new Dictionary<string, object?>()),
                new FunctionCallContent("second-call", "second_action", new Dictionary<string, object?>()),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [first, second],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await firstStarted.Task;
        runner.InvalidateForFreshTurn();
        _ = releaseFirst.TrySetResult();
        await runTask;

        Assert.Empty(actions);
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(message => message.Role));
        FunctionResultContent firstResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[0]);
        FunctionResultContent secondResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[1]);
        // The first call crossed its completion boundary: its natural result is retained without rollback.
        Assert.Equal("first natural result", firstResult.Result?.ToString());
        Assert.Equal("The action was cancelled before it completed.", secondResult.Result?.ToString());
    }

    /// <summary>
    /// Effects a non-cooperative tool committed before invalidation remain committed: its natural result is
    /// retained — never rolled back or misrepresented — while the remaining calls are still skipped with canonical
    /// cancellation results.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_AfterCommittedEffects_RetainsTheCommittedNaturalResult()
    {
        List<string> actions = [];
        CommittingTool committing = new();
        AIFunction second = AIFunctionFactory.Create(() => actions.Add("second"), "second_action");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("commit-call", CommittingTool.ToolName, new Dictionary<string, object?>()),
                new FunctionCallContent("second-call", "second_action", new Dictionary<string, object?>()),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [committing.Function, second],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await committing.Started.Task;
        runner.InvalidateForFreshTurn();
        _ = committing.Commit.TrySetResult();
        await runTask;

        Assert.True(committing.Committed, "A committed effect must never be rolled back.");
        Assert.Empty(actions);
        FunctionResultContent committedResult = Assert.IsType<FunctionResultContent>(
            client.Requests[1][2].Contents[0]);
        FunctionResultContent skippedResult = Assert.IsType<FunctionResultContent>(
            client.Requests[1][2].Contents[1]);
        Assert.Equal("commit-call", committedResult.CallId);
        Assert.Equal("committed result", committedResult.Result?.ToString());
        Assert.Equal("The action was cancelled before it completed.", skippedResult.Result?.ToString());
    }

    /// <summary>
    /// A tool completing at the same moment its batch is invalidated produces exactly one deterministic valid
    /// result for its call ID — its natural result — with no duplicate invocation, while every remaining call is
    /// skipped.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_RacingToolCompletion_ProducesExactlyOneResultWithoutDuplicateInvocation()
    {
        List<string> actions = [];
        AgentSessionRunner? runner = null;
        int invocations = 0;
        AIFunction racing = AIFunctionFactory.Create(
            () =>
            {
                invocations++;
                // The fresh invalidation lands as the tool's final act — exactly at its completion boundary.
                runner!.InvalidateForFreshTurn();
                return "natural race result";
            },
            "racing_action");
        AIFunction second = AIFunctionFactory.Create(() => actions.Add("second"), "second_action");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("race-call", "racing_action", new Dictionary<string, object?>()),
                new FunctionCallContent("second-call", "second_action", new Dictionary<string, object?>()),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        runner = CreateRunner(
            client,
            [racing, second],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(1, invocations);
        Assert.Empty(actions);
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(message => message.Role));
        Assert.Equal(2, client.Requests[1][2].Contents.Count);
        FunctionResultContent racingResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[0]);
        Assert.Equal("race-call", racingResult.CallId);
        Assert.Equal("natural race result", racingResult.Result?.ToString());
    }

    /// <summary>
    /// A wait-owned fresh invalidation — signalled while the wait is the in-flight active phase — records the stale
    /// latch without cancelling that phase: the wait completes naturally with its delivery, the batch's remaining
    /// calls are skipped with canonical cancellation results, and the single replacement request carries the
    /// wait's natural result without duplicated observation text.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_WithoutCancellingActivePhase_CompletesWaitNaturallyAndSkipsRemainingCalls()
    {
        List<string> actions = [];
        WaitLikeTool waitLike = new();
        AIFunction second = AIFunctionFactory.Create(() => actions.Add("second"), "second_action");
        ChatMessage batch = new(
            ChatRole.Assistant,
            [
                new FunctionCallContent("wait-call", WaitLikeTool.ToolName, new Dictionary<string, object?>()),
                new FunctionCallContent("second-call", "second_action", new Dictionary<string, object?>()),
            ]);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(batch),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [waitLike.Function, second],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await waitLike.Started.Task;
        // The wait-owned fresh signal arrives mid-wait: the stale latch is recorded without cancelling the wait.
        runner.InvalidateForFreshTurn(cancelActivePhase: false);
        _ = waitLike.Release.TrySetResult();
        await runTask;

        Assert.True(waitLike.CompletedNaturally, "The active wait must complete naturally after the no-cancel invalidation.");
        Assert.False(waitLike.ObservedCancellation, "A wait-owned fresh invalidation must not cancel the active phase token.");
        Assert.Empty(actions);
        Assert.Equal(2, client.Requests.Count);
        // The replacement request replays the exchange with the wait's natural result and no duplicated event text.
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(message => message.Role));
        FunctionResultContent waitResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[0]);
        FunctionResultContent secondResult = Assert.IsType<FunctionResultContent>(client.Requests[1][2].Contents[1]);
        Assert.Equal("wait-call", waitResult.CallId);
        Assert.Equal("wait delivered its window", waitResult.Result?.ToString());
        Assert.Equal("second-call", secondResult.CallId);
        Assert.Equal("The action was cancelled before it completed.", secondResult.Result?.ToString());
    }

    /// <summary>
    /// Node-lifetime cancellation racing a fresh invalidation wins: the session
    /// ends quietly, and no replacement request is issued.
    /// </summary>
    /// <remarks>
    /// The race is made deterministic with a barrier, not timing: the held request observes the fresh
    /// invalidation's cancellation but cannot complete it until the lifetime cancellation has also been issued, so
    /// the runner always sees both together. Without the barrier the runner could observe the fresh invalidation
    /// alone and legitimately start its replacement before the lifetime cancellation arrived — the distinct
    /// fresh-replacement behaviour covered by the fresh-turn invalidation tests.
    /// </remarks>
    [Fact]
    public async Task RunAsync_WhenLifetimeCancelsRacingFreshInvalidation_EndsQuietlyWithoutReplacementRequest()
    {
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource freshCancellationObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bothCancellationsIssued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(HoldUntilCancelledStep(
            requestStarted,
            freshCancellationObserved,
            bothCancellationsIssued.Task));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        Task runTask = runner.RunAsync(lifetime.Token);
        await requestStarted.Task;
        runner.InvalidateForFreshTurn();
        await freshCancellationObserved.Task;
        lifetime.Cancel();
        _ = bothCancellationsIssued.TrySetResult();
        await runTask;

        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// Invalidating after the session ended is a quiet no-op.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_AfterSessionEnded_IsAQuietNoOp()
    {
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        await runner.RunAsync(lifetime.Token);
        runner.InvalidateForFreshTurn();

        _ = Assert.Single(client.Requests);
    }

    /// <summary>Registration is correlation-only; canonical context owns request admission and speech delivery.</summary>
    [Fact]
    public async Task RegisterSpeechContinuation_DoesNotInterruptGenerationOrAddModelInput()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            HoldUntilReleasedStep(started, release, CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.RegisterSpeechContinuation(Continuation("voice", "group", 2));
        _ = Assert.Single(client.Requests);
        _ = release.TrySetResult();
        await runTask;

        Assert.Equal(2, client.Requests.Count);
        Assert.DoesNotContain(client.Requests[1], static message => message.Role == ChatRole.User);
    }

    /// <summary>Continuation identities still reject negative revisions before they reach correlation state.</summary>
    [Fact]
    public Task RegisterSpeechContinuation_RejectsNegativeRevision()
    {
        AgentSessionRunner runner = CreateRunner(new ScriptedSessionClient(), [CreateSpeakFunction(_ => { })], []);

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => runner.RegisterSpeechContinuation(Continuation("voice", "group", -1)));
        return Task.CompletedTask;
    }

    /// <summary>Several correlation registrations are independent and create no mutable model input.</summary>
    [Fact]
    public async Task RegisterSpeechContinuation_MultipleRegistrationsDoNotFabricateInput()
    {
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        runner.RegisterSpeechContinuation(Continuation("voice", "first", 1));
        runner.RegisterSpeechContinuation(Continuation("voice", "second", 1));
        await runner.RunAsync(lifetime.Token);

        Assert.DoesNotContain(client.Requests.SelectMany(static request => request), static message => message.Role == ChatRole.User);
    }

    /// <summary>
    /// Re-registering a grouped continuation remains correlation-only even for a later segment revision.
    /// </summary>
    [Fact]
    public async Task RegisterSpeechContinuation_SameGroupSegmentsDoNotAddModelInput()
    {
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        runner.RegisterSpeechContinuation(Continuation("voice", "group", 1));
        runner.RegisterSpeechContinuation(Continuation("voice", "group", 2));
        await runner.RunAsync(lifetime.Token);

        Assert.DoesNotContain(client.Requests.SelectMany(static request => request), static message => message.Role == ChatRole.User);
    }

    /// <summary>Fresh invalidation that linearises during validation wins over the stale assistant append.</summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringValidationDiscardsTheStaleAssistantResponse()
    {
        CancellationTokenSource lifetime = new();
        AgentSessionRunner? runner = null;
        CallbackArguments arguments = new(
            () => runner!.InvalidateForFreshTurn(),
            new Dictionary<string, object?> { ["speech"] = "Never spoken" });
        ScriptedSessionClient client = new(
            Respond(CreateCall("stale", SpeakToolName, arguments)),
            Respond(new ChatMessage(ChatRole.Assistant, [ValidSpeakCall("replacement", "Hello")])),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        await runner.RunAsync(lifetime.Token);

        Assert.Empty(client.Requests[1]);
    }

    /// <summary>A payload-free fresh replacement preserves accepted model input without fabricating text.</summary>
    [Fact]
    public async Task InvalidateForFreshTurn_WithoutPayloadPreservesExistingModelInput()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            HoldUntilCancelledStep(started, cancelled),
            Respond(new ChatMessage(ChatRole.Assistant, [ValidSpeakCall("replacement", "Hello")])),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Existing input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await started.Task;
        runner.InvalidateForFreshTurn();
        await cancelled.Task;
        await runTask;

        Assert.Equal("Existing input.", Assert.Single(client.Requests[1]).Text);
    }

    /// <summary>
    /// Transient transport failures — network, I/O, timeout, and retryable provider statuses — are retried
    /// transparently: never surfaced to the agent as a tool result or transcript entry.
    /// </summary>
    [Theory]
    [MemberData(nameof(TransientFailures))]
    public async Task RunAsync_WithTransientFailure_RetriesTransparentlyWithoutAgentVisibleSurface(
        Exception failure)
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            FailStep(failure),
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")],
            retryDelays: _immediateRetryDelays);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Hello"], speech);
        Assert.Equal(3, client.Requests.Count);
        // The failed attempt added nothing to the transcript: the retry replays the identical run input.
        Assert.Single(client.Requests[1], client.Requests[0][0]);
        Assert.DoesNotContain(
            failure.Message,
            string.Join(
                '\n',
                client.Requests[2]
                    .SelectMany(static message => message.Contents.OfType<FunctionResultContent>())
                    .Select(static result => result.Result?.ToString())),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A provider timeout — a task cancellation on a linked token that is not the phase token — is classified as a
    /// transient transport failure, never as an expected interruption: the retry logs a transient warning, never
    /// takes the interruption path, and adds no event text.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenProviderTimeoutRecovers_RetriesAsTransientFailureWithoutInterruptionSemantics()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            FailStep(CreateTransportTimeoutCancellation()),
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        CapturingLoggerFactory loggerFactory = new(LogLevel.Debug);
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")],
            logger: loggerFactory.CreateLogger("test"),
            retryDelays: _immediateRetryDelays);

        await runner.RunAsync(lifetime.Token);

        Assert.Equal(["Hello"], speech);
        Assert.Equal(3, client.Requests.Count);
        // The retry replayed the identical transcript: no interruption semantics added event text.
        Assert.Single(client.Requests[1], client.Requests[0][0]);
        Assert.Contains(loggerFactory.Entries, entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("failed transiently", StringComparison.Ordinal));
        Assert.DoesNotContain(loggerFactory.Entries, entry =>
            entry.Message.Contains("interrupted", StringComparison.Ordinal));
    }

    /// <summary>
    /// Retry exhaustion ends the session through the contained failure path: one contained exception wrapping
    /// the final transport failure, after exactly the configured number of retries.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenTransientFailuresExhaustRetries_EndsSessionThroughContainedFailure()
    {
        HttpRequestException failure = new("connection reset");
        ScriptedSessionClient client = new(
            FailStep(failure),
            FailStep(failure),
            FailStep(failure),
            FailStep(failure));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            retryDelays: _immediateRetryDelays);

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.Contains("exhausted its transport retries", error.Message, StringComparison.Ordinal);
        Assert.Same(failure, error.InnerException);
        Assert.Equal(4, client.Requests.Count);
    }

    /// <summary>
    /// Persistent provider timeouts — task cancellations on a linked token that is not the phase token — exhaust
    /// the bounded transport retries into the contained session end instead of looping on interruption fresh
    /// requests.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenProviderTimeoutsPersist_ExhaustsRetriesIntoContainedSessionEnd()
    {
        OperationCanceledException failure = CreateTransportTimeoutCancellation();
        ScriptedSessionClient client = new(
            FailStep(failure),
            FailStep(failure),
            FailStep(failure),
            FailStep(failure));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            retryDelays: _immediateRetryDelays);

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.Contains("exhausted its transport retries", error.Message, StringComparison.Ordinal);
        Assert.Same(failure, error.InnerException);
        // The same request retried to exhaustion; the loop never escalated to unbounded fresh requests.
        Assert.Equal(4, client.Requests.Count);
    }

    /// <summary>
    /// Non-retryable provider statuses end the session through the contained failure path on the first attempt,
    /// like every non-transient failure.
    /// </summary>
    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task RunAsync_WithNonRetryableProviderStatus_FailsContainedWithoutRetry(int status)
    {
        ScriptedSessionClient client = new(FailStep(CreateProviderException(status)));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            retryDelays: _immediateRetryDelays);

        AgentSessionException error = await Assert.ThrowsAsync<AgentSessionException>(
            () => runner.RunAsync(CancellationToken.None));

        Assert.DoesNotContain("exhausted", error.Message, StringComparison.Ordinal);
        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// Node-lifetime cancellation before the first request ends the session quietly without issuing any request.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithPreCancelledLifetime_IssuesNoRequest()
    {
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);
        lifetime.Cancel();

        await runner.RunAsync(lifetime.Token);

        Assert.Empty(client.Requests);
    }

    /// <summary>
    /// Node-lifetime cancellation during an in-flight request ends the session quietly — the cancellation is
    /// never a backend failure and is never retried.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenLifetimeCancelsDuringGeneration_EndsQuietlyWithoutRetry()
    {
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            HoldUntilCancelledStep(requestStarted),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        Task runTask = runner.RunAsync(lifetime.Token);
        await requestStarted.Task;
        lifetime.Cancel();
        await runTask;

        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// Lifetime cancellation that arrives with an invalid provider payload wins over response recovery, so no fresh
    /// request is made after the session lifetime ends.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenLifetimeCancelsWithInvalidResponse_EndsQuietlyWithoutRecoveryRequest()
    {
        using CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(_ =>
        {
            lifetime.Cancel();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ordinary text")));
        });
        AgentSessionRunner runner = CreateRunner(client, [CreateSpeakFunction(_ => { })], []);

        await runner.RunAsync(lifetime.Token);

        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// Node-lifetime cancellation during a retry delay ends the session quietly instead of retrying.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenLifetimeCancelsDuringRetryDelay_EndsQuietlyWithoutRetry()
    {
        ScriptedSessionClient client = new(FailStep(new HttpRequestException("connection reset")));
        using CancellationTokenSource lifetime = new();
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            retryDelays: [Timeout.InfiniteTimeSpan]);
        Task runTask = runner.RunAsync(lifetime.Token);
        await WaitForAttemptsAsync(client, attemptCount: 1);
        lifetime.Cancel();

        await runTask;

        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// Lifetime cancellation aborts invalid-response recovery backoff before a fresh request can be issued.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenLifetimeCancelsDuringInvalidResponseRecoveryBackoff_EndsQuietlyWithoutRecoveryRequest()
    {
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(Respond(invalid));
        using CancellationTokenSource lifetime = new();
        var recoveryPolicy = new ObservingInvalidResponseRecoveryPolicy();
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [],
            invalidResponseRecoveryPolicy: recoveryPolicy);
        Task runTask = runner.RunAsync(lifetime.Token);
        await recoveryPolicy.Started.Task;
        lifetime.Cancel();

        await runTask;

        await recoveryPolicy.CancellationObserved.Task;
        _ = Assert.Single(client.Requests);
    }

    /// <summary>
    /// A fresh invalidation during invalid-response backoff supersedes recovery without consuming its budget: the
    /// streak from the superseded response is not carried forward, so the replacement request's own invalid
    /// response still receives a full backoff before any exhaustion, and the replacement request carries the fresh
    /// replacement request instead of a recovery request.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringInvalidResponseRecoveryBackoff_DoesNotConsumeRecoveryBudget()
    {
        var recoveryPolicy = new ObservingInvalidResponseRecoveryPolicy(consecutiveFailureBudget: 2);
        using CancellationTokenSource lifetime = new();
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(
            Respond(invalid),
            Respond(invalid));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Run input.")],
            invalidResponseRecoveryPolicy: recoveryPolicy);
        Task runTask = runner.RunAsync(lifetime.Token);
        await recoveryPolicy.Started.Task;
        runner.InvalidateForFreshTurn();
        await WaitForBackoffCallsAsync(recoveryPolicy, backoffCallCount: 2);
        lifetime.Cancel();

        await runTask;

        // Backoff #2 for the replacement request's own invalid response proves the superseded streak never
        // consumed the budget of two: consumption would have exhausted recovery before a second backoff.
        Assert.Equal(2, recoveryPolicy.BackoffCallCount);
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(["Run input."], client.Requests[1].Select(message => message.Text));
    }

    /// <summary>
    /// A fresh invalidation arriving during a transport-retry delay supersedes the pending retry: the stale
    /// request is never re-issued, the transport-retry budget is not consumed by the invalidation, and the fresh
    /// request replaces it.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringTransportRetryDelay_SupersedesThePendingRetry()
    {
        List<string> speech = [];
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            FailStep(new HttpRequestException("connection reset")),
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")],
            retryDelays: [TimeSpan.FromMilliseconds(20)]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await WaitForAttemptsAsync(client, attemptCount: 1);
        runner.InvalidateForFreshTurn();
        await runTask;

        Assert.Equal(["Hello"], speech);
        // The failed attempt, the replacement request, and the final replay: no retry of the stale request.
        Assert.Equal(3, client.Requests.Count);
        Assert.Single(client.Requests[1], client.Requests[0][0]);
    }

    /// <summary>
    /// Freshness that linearises while a speak submission is still pending cancels it — speak-tool selection alone
    /// remains ordinary cancellable work — and the racing admission transaction is refused: its commit never runs,
    /// while the assistant call ID still receives exactly one protocol-valid cancelled result.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_FreshnessFirst_RefusesAdmissionAndCancelsPendingSpeak()
    {
        AgentSessionRunner? runner = null;
        AdmissionSpeakTool speak = new(() => runner!, admitBeforeBlocking: false);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [speak.Function], [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await speak.Started.Task;
        runner.InvalidateForFreshTurn();
        await WaitForConditionAsync(() => speak.CancellationObserved && speak.Admitted.HasValue);

        Assert.True(speak.CancellationObserved, "The pending speak phase must be cancelled by the cue.");
        Assert.False(speak.Committed, "A cue-first arbitration must refuse the admission transaction's commit.");
        Assert.False(speak.Admitted, "The gate must refuse admission while the cue hold is pending.");
        Assert.False(speak.CompletedNaturally);

        await runTask;

        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool],
            client.Requests[1].Select(message => message.Role));
        FunctionResultContent result = Assert.IsType<FunctionResultContent>(
            Assert.Single(client.Requests[1][2].Contents));
        Assert.Equal("speak-call", result.CallId);
        Assert.Equal("The action was cancelled before it completed.", result.Result?.ToString());
    }

    /// <summary>
    /// A submission whose admission commits before continuation registration settles naturally; canonical request
    /// context owns the speech delivery, so registration itself neither adds model input nor invalidates a request.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_AdmissionFirst_AssociatesProtectionAndSettlesNaturally()
    {
        AgentSessionRunner? runner = null;
        AdmissionSpeakTool speak = new(() => runner!, admitBeforeBlocking: true);
        AIFunction followUp = AIFunctionFactory.Create(() => "follow-up done", "follow_up_action");
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            Respond(CreateCall("after-call", "follow_up_action")),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [speak.Function, followUp], [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await speak.Started.Task;
        Assert.True(speak.Admitted, "The admission transaction must commit while no cue hold is pending.");
        Assert.True(speak.Committed);

        runner.RegisterSpeechContinuation(Continuation("player-voice", "group", 1));
        await Task.Delay(100);
        Assert.False(
            speak.CancellationObserved,
            "A cue whose submission was admitted first must never cancel the protected speak.");
        Assert.False(speak.CompletedNaturally);

        _ = speak.Release.TrySetResult();
        await runTask;

        Assert.True(speak.CompletedNaturally, "The protected speak settles naturally after its release.");
        Assert.Equal(3, client.Requests.Count);
        FunctionResultContent speakResult = Assert.IsType<FunctionResultContent>(
            Assert.Single(client.Requests[1][2].Contents));
        Assert.Equal("speak-call", speakResult.CallId);
        Assert.Equal("spoken naturally", speakResult.Result?.ToString());
        Assert.DoesNotContain(client.Requests[1], static message => message.Role == ChatRole.User && message.Text is not "Run input.");
    }

    /// <summary>
    /// A speak-shaped tool that never reaches its admission transaction is still ordinary cancellable work: fresh
    /// invalidation cancels it and its call ID receives the canonical cancelled result.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_SpeakSelectionAlone_RemainsCancellableByFreshness()
    {
        AgentSessionRunner? runner = null;
        AdmissionSpeakTool speak = new(() => runner!, admitBeforeBlocking: false, attemptAdmissionOnCancel: false);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [speak.Function], [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await speak.Started.Task;
        runner.InvalidateForFreshTurn();
        await WaitForConditionAsync(() => speak.CancellationObserved);
        Assert.Null(speak.Admitted);

        await runTask;

        FunctionResultContent result = Assert.IsType<FunctionResultContent>(
            Assert.Single(client.Requests[1][2].Contents));
        Assert.Equal("The action was cancelled before it completed.", result.Result?.ToString());
    }

    /// <summary>
    /// Admission registration follows the composition-registered per-function phase policy, never the function
    /// name: an arbitrary-named function bound with the admission-arbitration policy registers its
    /// pending-admission phase and admits with no cue pending, while the literal speak function name without a
    /// bound policy stays ordinary work whose admission transaction is unavailable.
    /// </summary>
    [Fact]
    public async Task ToolPhaseAdmission_RegistersByCompositionPolicy_NeverByFunctionName()
    {
        AgentSessionRunner? arbitratedRunner = null;
        AdmissionProbingTool arbitrated = new(() => arbitratedRunner!);
        CancellationTokenSource arbitratedLifetime = new();
        ScriptedSessionClient arbitratedClient = new(
            Respond(CreateCall(
                "arbitrary-call",
                AdmissionProbingTool.ProbingToolName,
                new Dictionary<string, object?> { ["speech"] = "Hi" })),
            EndQuietly(arbitratedLifetime));
        arbitratedRunner = CreateRunner(
            arbitratedClient,
            [AgentSessionPhasePolicy.AdmissionArbitration.Bind(arbitrated.Function)],
            []);

        await arbitratedRunner.RunAsync(arbitratedLifetime.Token);

        Assert.True(
            arbitrated.Admitted,
            "A policy-bound function must register its pending-admission phase whatever its name.");
        Assert.True(arbitrated.Committed, "The admission transaction must commit the arbitrated submission.");

        AgentSessionRunner? unboundRunner = null;
        AdmissionProbingTool unbound = new(() => unboundRunner!, SpeakToolName);
        CancellationTokenSource unboundLifetime = new();
        ScriptedSessionClient unboundClient = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hi" })),
            EndQuietly(unboundLifetime));
        unboundRunner = CreateRunner(unboundClient, [unbound.Function], []);

        await unboundRunner.RunAsync(unboundLifetime.Token);

        Assert.False(
            unbound.Admitted,
            "The speak function name alone must no longer register admission arbitration.");
        Assert.False(unbound.Committed, "An unbound function's admission attempt must commit nothing.");
    }

    /// <summary>
    /// Runner-only speech-key registration does not protect an admitted speak: canonical request context owns
    /// continuation admission, so direct freshness still cancels the runner phase.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_DirectFreshInvalidationCancelsTheAdmittedSpeak()
    {
        AgentSessionRunner? runner = null;
        AdmissionSpeakTool speak = new(() => runner!, admitBeforeBlocking: true);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [speak.Function], [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await speak.Started.Task;
        runner.InvalidateForFreshTurn(
            new HashSet<SpeechContinuationKey> { Continuation("player-voice", "group", 1) });
        await WaitForConditionAsync(() => speak.CancellationObserved);
        await runTask;

        Assert.False(speak.CompletedNaturally);
        Assert.Equal(2, client.Requests.Count);
        FunctionResultContent speakResult = Assert.IsType<FunctionResultContent>(
            Assert.Single(client.Requests[1][2].Contents));
        Assert.Equal("The action was cancelled before it completed.", speakResult.Result?.ToString());
    }

    /// <summary>
    /// A fresh invalidation carrying an unrelated — or absent — speech key withdraws an admitted speak that has
    /// not crossed playback hand-off: protection applies only to the matching player-speech lifecycle.
    /// </summary>
    /// <param name="unrelatedKeyMode">0: absent keys, 1: empty key set, 2: another speaker's key.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SpeechAdmission_UnrelatedFreshInvalidation_CancelsTheAdmittedSpeak(int unrelatedKeyMode)
    {
        IReadOnlySet<SpeechContinuationKey>? freshSpeechKeys;
        switch (unrelatedKeyMode)
        {
            case 1:
                HashSet<SpeechContinuationKey> empty = [];
                freshSpeechKeys = empty;
                break;
            case 2:
                HashSet<SpeechContinuationKey> otherSpeaker = [Continuation("other-voice", "group", 1)];
                freshSpeechKeys = otherSpeaker;
                break;
            default:
                freshSpeechKeys = null;
                break;
        }
        AgentSessionRunner? runner = null;
        AdmissionSpeakTool speak = new(() => runner!, admitBeforeBlocking: true);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [speak.Function], [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await speak.Started.Task;
        runner.RegisterSpeechContinuation(Continuation("player-voice", "group", 1));

        runner.InvalidateForFreshTurn(freshSpeechKeys);
        await WaitForConditionAsync(() => speak.CancellationObserved);
        Assert.False(speak.CompletedNaturally, "Unrelated freshness must withdraw the unhand-offed submission.");

        lifetime.Cancel();
        await runTask;
    }

    /// <summary>
    /// Node-lifetime cancellation remains terminal even against an admitted protected speak: the phase's
    /// lifetime-linked token fires, the session ends quietly, and no replacement request is issued.
    /// </summary>
    [Fact]
    public async Task SpeechAdmission_WhenLifetimeCancels_EndsAdmittedSpeakQuietly()
    {
        AgentSessionRunner? runner = null;
        AdmissionSpeakTool speak = new(() => runner!, admitBeforeBlocking: true);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("speak-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        runner = CreateRunner(client, [speak.Function], [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await speak.Started.Task;
        runner.RegisterSpeechContinuation(Continuation("player-voice", "group", 1));
        lifetime.Cancel();

        await runTask;
        await WaitForConditionAsync(() => speak.CancellationObserved);

        _ = Assert.Single(client.Requests);
        Assert.False(speak.CompletedNaturally);
    }

    /// <summary>
    /// Fresh invalidation during the transport-retry delay supersedes the pending retry without consuming its budget:
    /// the stale request is never re-issued and the replacement request needs no observation payload.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringTransportRetryDelay_SupersedesRetryWithoutConsumingBudget()
    {
        List<string> speech = [];
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            FailStep(new HttpRequestException("connection reset")),
            Respond(CreateCall(
                "speak-call",
                SpeakToolName,
                new Dictionary<string, object?> { ["speech"] = "Hello" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(speech.Add)],
            [new ChatMessage(ChatRole.User, "Run input.")],
            retryDelays: [TimeSpan.FromMilliseconds(20)]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await WaitForAttemptsAsync(client, attemptCount: 1);
        runner.InvalidateForFreshTurn();
        await Task.Delay(50);

        await runTask;

        Assert.Equal(["Hello"], speech);
        // The failed attempt, the replacement request, and the final replay: no retry of the stale request.
        Assert.Equal(3, client.Requests.Count);
        Assert.Single(client.Requests[1], client.Requests[0][0]);
    }

    /// <summary>
    /// Fresh invalidation during invalid-response recovery backoff supersedes recovery without consuming its budget:
    /// the streak is not carried forward and the replacement request follows the settled hold.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringInvalidResponseRecoveryBackoff_WithoutPayloadDoesNotConsumeRecoveryBudget()
    {
        var recoveryPolicy = new ObservingInvalidResponseRecoveryPolicy(consecutiveFailureBudget: 2);
        using CancellationTokenSource lifetime = new();
        ChatResponse invalid = new(new ChatMessage(ChatRole.Assistant, "ordinary text"));
        ScriptedSessionClient client = new(
            Respond(invalid),
            Respond(invalid));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Run input.")],
            invalidResponseRecoveryPolicy: recoveryPolicy);
        Task runTask = runner.RunAsync(lifetime.Token);
        await recoveryPolicy.Started.Task;
        runner.InvalidateForFreshTurn();
        await WaitForBackoffCallsAsync(recoveryPolicy, backoffCallCount: 2);
        lifetime.Cancel();

        await runTask;

        // Backoff #2 for the replacement request's own invalid response proves the superseded streak never
        // consumed the budget of two.
        Assert.Equal(2, recoveryPolicy.BackoffCallCount);
        Assert.Equal(2, client.Requests.Count);
    }

    /// <summary>
    /// Fresh invalidation cancels an active wait-shaped tool co-operatively — Mind's accumulation ownership is
    /// Mind-level state the runner never touches — and the wait call ID still receives exactly one result before
    /// the payload-free replacement request.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringActiveWait_CancelsTheWaitToolWithOneResultPerCallID()
    {
        WaitLikeTool waitLike = new();
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            Respond(CreateCall("wait-call", WaitLikeTool.ToolName)),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [waitLike.Function],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await waitLike.Started.Task;
        runner.InvalidateForFreshTurn();
        await WaitForConditionAsync(() => waitLike.ObservedCancellation);
        Assert.False(waitLike.CompletedNaturally);

        await runTask;

        FunctionResultContent result = Assert.IsType<FunctionResultContent>(
            Assert.Single(client.Requests[1][2].Contents));
        Assert.Equal("wait-call", result.CallId);
        Assert.Equal("The action was cancelled before it completed.", result.Result?.ToString());
    }

    /// <summary>
    /// A non-cooperative provider response returned after fresh invalidation is discarded whole: the replacement
    /// request replays only accepted history and never the stale call.
    /// </summary>
    [Fact]
    public async Task InvalidateForFreshTurn_DuringGeneration_DiscardsTheLateResponse()
    {
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseGeneration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource lifetime = new();
        ScriptedSessionClient client = new(
            HoldUntilReleasedStep(
                requestStarted,
                releaseGeneration,
                CreateCall("late-call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Never runs" })),
            EndQuietly(lifetime));
        AgentSessionRunner runner = CreateRunner(
            client,
            [CreateSpeakFunction(_ => { })],
            [new ChatMessage(ChatRole.User, "Run input.")]);

        Task runTask = runner.RunAsync(lifetime.Token);
        await requestStarted.Task;
        runner.InvalidateForFreshTurn();
        _ = releaseGeneration.TrySetResult();
        await runTask;

        // The late stale response never entered the transcript: the replacement carries only prior accepted input.
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(
            ["Run input."],
            client.Requests[1].Select(static message => message.Text));
    }

    /// <summary>
    /// Duplicate production function names and non-function tools are rejected before any request.
    /// </summary>
    [Fact]
    public void Ctor_WithDuplicateOrNonFunctionTools_RejectsBeforeAnyRequest()
    {
        ScriptedSessionClient client = new();
        AIFunction first = AIFunctionFactory.Create(() => { }, "duplicate_action");
        AIFunction second = AIFunctionFactory.Create(() => { }, "duplicate_action");

        _ = Assert.Throws<AgentSessionException>(() => CreateRunner(client, [first, second], []));
        _ = Assert.Throws<AgentSessionException>(
            () => CreateRunner(client, [new NonFunctionTool("opaque_tool")], []));

        Assert.Empty(client.Requests);
    }

    /// <summary>
    /// Gets representative malformed, call-free, duplicate-identifier, unknown-tool, and schema-invalid responses.
    /// Text content alongside a valid call is tolerated and therefore not listed here.
    /// </summary>
    public static TheoryData<ChatResponse> InvalidResponses =>
    [
        new ChatResponse(),
        new ChatResponse(new ChatMessage(ChatRole.Assistant, "ordinary text")),
        new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            [
                ValidSpeakCall("duplicate", "One"),
                ValidSpeakCall("duplicate", "Two"),
            ])),
        new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            [new FunctionCallContent("call", "unknown_action", new Dictionary<string, object?>())])),
        new ChatResponse(new ChatMessage(
            ChatRole.User,
            [new FunctionCallContent("call", SpeakToolName, new Dictionary<string, object?>())])),
        new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            [new FunctionCallContent(" ", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })])),
        new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            [new ErrorContent("refusal or adapter error")])),
        new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            [new FunctionCallContent("call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })
            {
                Exception = new InvalidOperationException("Malformed adapter arguments."),
            }])),
        new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            [new TextReasoningContent("reasoning without any call")])),
    ];

    /// <summary>
    /// Gets one response per invalid-response validation branch with the reason fragment its rejection must carry.
    /// </summary>
    public static TheoryData<ChatResponse, string> BranchSpecificRejections
    {
        get;
    } = new()
    {
        {
            new ChatResponse(),
            "the response carried no messages"
        },
        {
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "ordinary text")),
            "the response carried no function calls"
        },
        {
            new ChatResponse(new ChatMessage(ChatRole.User, [ValidSpeakCall("role-call", "Must not run")])),
            "message 1 carried role 'user' instead of 'assistant'"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new ErrorContent("refusal or adapter error")])),
            "content of type 'ErrorContent'"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent("call", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })
                {
                    Exception = new InvalidOperationException("Malformed adapter arguments."),
                }])),
            "failed to parse: Malformed adapter arguments."
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent(
                    "informational-call",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = "Hello" })
                {
                    InformationalOnly = true,
                }])),
            "was informational only and requests no invocation"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent(" ", SpeakToolName, new Dictionary<string, object?> { ["speech"] = "Hello" })])),
            "carried no call ID"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [
                    ValidSpeakCall("duplicate", "One"),
                    ValidSpeakCall("duplicate", "Two"),
                ])),
            "call ID 'duplicate' appeared more than once in the same response"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent("call", "unknown_action", new Dictionary<string, object?>())])),
            "targeted unknown tool 'unknown_action'"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new TextReasoningContent("reasoning without any call")])),
            "the response carried no function calls"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent("null-arguments-call", SpeakToolName, null)])),
            "supplied no arguments object"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent(
                    "wrong-type-call",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = 123 })])),
            "arguments.speech: expected type 'string' but the parsed value is of kind 'Number'"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent("missing-required-call", SpeakToolName, new Dictionary<string, object?>())])),
            "the required property 'speech' is missing"
        },
        {
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                [new FunctionCallContent(
                    "unserialisable-call",
                    SpeakToolName,
                    new Dictionary<string, object?> { ["speech"] = new Func<string>(() => "unserialisable") })])),
            "the parsed arguments could not be serialised for schema validation"
        },
    };

    /// <summary>
    /// Gets argument dictionaries that fail the production tool's JSON schema.
    /// </summary>
    public static TheoryData<IDictionary<string, object?>> SchemaMismatchedArguments =>
    [
        new Dictionary<string, object?> { ["speech"] = 123 },
        new Dictionary<string, object?>(),
    ];

    /// <summary>
    /// Gets transport failures the runtime must retry transparently.
    /// </summary>
    public static TheoryData<Exception> TransientFailures =>
    [
        new HttpRequestException("network unreachable"),
        new IOException("connection dropped"),
        new TimeoutException("provider timed out"),
        CreateProviderException(408),
        CreateProviderException(429),
        CreateProviderException(503),
        new TaskCanceledException("The provider request timed out.", new TimeoutException("timed out")),
        CreateTransportTimeoutCancellation(),
    ];

    private static ClientResultException CreateProviderException(int status)
        => new($"Provider returned status {status}.", new StubPipelineResponse(status));

    /// <summary>
    /// Creates the provider/HTTP timeout shape: an operation cancellation on an unrelated, already-cancelled
    /// token — a linked timeout token rather than the runner's phase token — carrying no inner
    /// <see cref="TimeoutException" />.
    /// </summary>
    private static OperationCanceledException CreateTransportTimeoutCancellation()
    {
        CancellationTokenSource timeoutCancellation = new();
        timeoutCancellation.Cancel();
        return new OperationCanceledException(
            "The request was cancelled by the provider timeout.",
            timeoutCancellation.Token);
    }

    private static FunctionCallContent ValidSpeakCall(string callId, string speech)
        => new(
            callId,
            SpeakToolName,
            new Dictionary<string, object?> { ["speech"] = speech });

    private static SpeechContinuationKey Continuation(string source, string turn, long revision)
        => new(source, turn, checked((int)revision));

    private static AIFunction CreateSpeakFunction(Action<string> action)
        // Composition registers the speak function's admission-arbitration policy, mirroring the AgenticMind wiring
        // so the name alone never decides phase registration.
        => AgentSessionPhasePolicy.AdmissionArbitration.Bind(
            AIFunctionFactory.Create(
                (string speech) =>
                {
                    action(speech);
                    return "Spoken.";
                },
                SpeakToolName,
                "Speak aloud."));

    private static AIFunction CreateInstantFunction(string name)
        => AIFunctionFactory.Create(() => $"{name} result.", name, $"{name} description.");

    private static string ThrowingSpeak(string speech)
        => throw new InvalidOperationException($"Sensitive tool detail: {speech}");

    private static ChatMessage CreateCall(
        string callId,
        string name,
        IDictionary<string, object?>? arguments = null)
        => new(
            ChatRole.Assistant,
            [new FunctionCallContent(callId, name, arguments ?? new Dictionary<string, object?>())]);

    private static string? Text(ChatMessage message)
        => message.Contents.OfType<TextContent>().SingleOrDefault()?.Text;

    private static Func<CancellationToken, Task<ChatResponse>> Respond(ChatMessage message)
        => _ => Task.FromResult(new ChatResponse(message));

    private static Func<CancellationToken, Task<ChatResponse>> Respond(ChatResponse response)
        => _ => Task.FromResult(response);

    private static Func<CancellationToken, Task<ChatResponse>> FailStep(Exception exception)
        => _ => Task.FromException<ChatResponse>(exception);

    /// <summary>
    /// Creates a step that ends the session quietly: the lifetime token cancels and the request throws the
    /// expected cancellation the runtime never treats as a backend failure.
    /// </summary>
    private static Func<CancellationToken, Task<ChatResponse>> EndQuietly(CancellationTokenSource lifetime)
        => cancellationToken =>
        {
            lifetime.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException(cancellationToken);
        };

    private static Func<CancellationToken, Task<ChatResponse>> HoldUntilCancelledStep(
        TaskCompletionSource requestStarted,
        TaskCompletionSource? cancellationObserved = null,
        Task? releaseCancelledRequest = null)
        => async cancellationToken =>
        {
            _ = requestStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _ = cancellationObserved?.TrySetResult();
                if (releaseCancelledRequest is not null)
                {
                    await releaseCancelledRequest;
                }

                throw;
            }

            return new ChatResponse();
        };

    /// <summary>
    /// Creates a step that holds its request until released and then returns the supplied message — ignoring the
    /// cancellation token — to model a provider whose generation completes naturally or returns late after a
    /// fresh-turn cancellation.
    /// </summary>
    private static Func<CancellationToken, Task<ChatResponse>> HoldUntilReleasedStep(
        TaskCompletionSource requestStarted,
        TaskCompletionSource release,
        ChatMessage message)
        => async cancellationToken =>
        {
            _ = cancellationToken;
            _ = requestStarted.TrySetResult();
            await release.Task;
            return new ChatResponse(message);
        };

    private static AgentSessionRunner CreateRunner(
        ScriptedSessionClient client,
        IList<AITool> tools,
        IReadOnlyList<ChatMessage> runInputMessages,
        ILogger? logger = null,
        bool enableReasoningLogging = true,
        IReadOnlyList<TimeSpan>? retryDelays = null,
        IInvalidResponseRecoveryPolicy? invalidResponseRecoveryPolicy = null,
        IAgentRequestContextSource? requestContextSource = null,
        IAgentSessionTranscriptSink? transcriptSink = null)
        => new(
            client,
            Instructions,
            runInputMessages,
            tools,
            logger ?? NullLogger.Instance,
            enableReasoningLogging,
            retryDelays,
            invalidResponseRecoveryPolicy ?? _immediateInvalidResponseRecoveryPolicy,
            requestContextSource,
            transcriptSink);

    private static async Task WaitForAttemptsAsync(ScriptedSessionClient client, int attemptCount)
    {
        for (int index = 0; index < 500 && client.Requests.Count < attemptCount; index++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(attemptCount, client.Requests.Count);
    }

    private static async Task WaitForBackoffCallsAsync(ObservingInvalidResponseRecoveryPolicy policy, int backoffCallCount)
    {
        for (int index = 0; index < 500 && policy.BackoffCallCount < backoffCallCount; index++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(backoffCallCount, policy.BackoffCallCount);
    }

    private static async Task WaitForConditionAsync(Func<bool> condition)
    {
        for (int index = 0; index < 500 && !condition(); index++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The expected condition was not met within the polling budget.");
    }

    /// <summary>
    /// Minimal response surface for <see cref="ClientResultException" /> status classification; only
    /// <see cref="Status" /> is consulted by the retry policy.
    /// </summary>
    private sealed class StubPipelineResponse(int status) : PipelineResponse
    {
        public override int Status => status;

        public override BinaryData Content => BinaryData.Empty;

        public override Stream? ContentStream
        {
            get => Stream.Null;
            set => _ = value;
        }

        public override string ReasonPhrase => "Stub";

        protected override PipelineResponseHeaders HeadersCore => null!;

        public override BinaryData BufferContent(CancellationToken cancellationToken) => Content;

        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(Content);

        public override void Dispose()
        {
        }
    }

    private sealed class NonFunctionTool(string name) : AITool
    {
        public override string Name => name;
    }

    private sealed class CallbackArguments(Action callback, IDictionary<string, object?> inner)
        : IDictionary<string, object?>
    {
        private bool _called;

        public object? this[string key]
        {
            get
            {
                CallOnce();
                return inner[key];
            }
            set
            {
                CallOnce();
                inner[key] = value;
            }
        }

        public ICollection<string> Keys => inner.Keys;

        public ICollection<object?> Values => inner.Values;

        public int Count => inner.Count;

        public bool IsReadOnly => inner.IsReadOnly;

        public void Add(string key, object? value) => inner.Add(key, value);

        public void Add(KeyValuePair<string, object?> item) => inner.Add(item);

        public void Clear() => inner.Clear();

        public bool Contains(KeyValuePair<string, object?> item)
            => inner.Contains(item);

        public bool ContainsKey(string key) => inner.ContainsKey(key);

        public void CopyTo(KeyValuePair<string, object?>[] array, int arrayIndex)
            => inner.CopyTo(array, arrayIndex);

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            CallOnce();
            return inner.GetEnumerator();
        }

        public bool Remove(string key) => inner.Remove(key);

        public bool Remove(KeyValuePair<string, object?> item)
            => inner.Remove(item);

        public bool TryGetValue(string key, out object? value) => inner.TryGetValue(key, out value);

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private void CallOnce()
        {
            if (!_called)
            {
                _called = true;
                callback();
            }
        }
    }
    /// <summary>
    /// Deterministic in-flight tool whose completion the test controls: it completes naturally when released and
    /// co-operatively cancels when its token fires, so an invalidation can be signalled while the
    /// tool is provably executing.
    /// </summary>
    private sealed class ControlledTool
    {
        public const string ToolName = "controlled_action";

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Completed
        {
            get;
            private set;
        }

        public AIFunction Function => AIFunctionFactory.Create(InvokeAsync, ToolName);

        private async Task<string> InvokeAsync(CancellationToken cancellationToken)
        {
            _ = Started.TrySetResult();
            Task completed = await Task.WhenAny(Release.Task, Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken));
            if (!ReferenceEquals(completed, Release.Task))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            Completed = true;
            return "controlled result";
        }
    }

    /// <summary>
    /// Wait-shaped in-flight tool modelling an observation wait as the active phase: it records whether its phase
    /// token fired — proving whether an invalidation cancelled it — and completes naturally with a delivered-window
    /// result only when released without cancellation.
    /// </summary>
    private sealed class WaitLikeTool
    {
        public const string ToolName = "wait_like_action";

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CompletedNaturally
        {
            get;
            private set;
        }

        public bool ObservedCancellation
        {
            get;
            private set;
        }

        public AIFunction Function => AIFunctionFactory.Create(InvokeAsync, ToolName);

        private async Task<string> InvokeAsync(CancellationToken cancellationToken)
        {
            _ = Started.TrySetResult();
            Task completed = await Task.WhenAny(Release.Task, Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken));
            if (!ReferenceEquals(completed, Release.Task))
            {
                ObservedCancellation = true;
                cancellationToken.ThrowIfCancellationRequested();
            }

            CompletedNaturally = true;
            return "wait delivered its window";
        }
    }

    /// <summary>
    /// Non-cooperative tool that ignores cancellation and commits its effect once released, modelling a call that
    /// crossed its commit boundary before a fresh-turn invalidation arrived.
    /// </summary>
    private sealed class CommittingTool
    {
        public const string ToolName = "committing_action";

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Commit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Committed
        {
            get;
            private set;
        }

        public AIFunction Function => AIFunctionFactory.Create(InvokeAsync, ToolName);

        private async Task<string> InvokeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = Started.TrySetResult();
            await Commit.Task;
            Committed = true;
            return "committed result";
        }
    }

    /// <summary>
    /// Speak-shaped in-flight tool driving the runner's admission transaction deterministically:
    /// it can block before or after attempting admission, records whether the transaction's commit ran, whether
    /// admission was granted, and whether its phase token fired, and completes naturally only when released
    /// without cancellation.
    /// </summary>
    private sealed class AdmissionSpeakTool(
        Func<AgentSessionRunner> runnerResolver,
        bool admitBeforeBlocking,
        bool attemptAdmissionOnCancel = true)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Committed
        {
            get;
            private set;
        }

        public bool? Admitted
        {
            get;
            private set;
        }

        public bool CancellationObserved
        {
            get;
            private set;
        }

        public bool CompletedNaturally
        {
            get;
            private set;
        }

        public AIFunction Function
            // Composition registers the speak function's admission-arbitration policy.
            => AgentSessionPhasePolicy.AdmissionArbitration.Bind(
                AIFunctionFactory.Create(
                    (string speech, CancellationToken cancellationToken) => InvokeAsync(speech, cancellationToken),
                    SpeakToolName));

        private async Task<string> InvokeAsync(string speech, CancellationToken cancellationToken)
        {
            _ = speech;
            if (!admitBeforeBlocking)
            {
                _ = Started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    CancellationObserved = true;
                    if (attemptAdmissionOnCancel)
                    {
                        // The racing submission attempts the transaction while unwinding: a cue-first hold must
                        // refuse it, committing nothing.
                        Admitted = runnerResolver().TryAdmitToolPhase(() => Committed = true);
                    }

                    throw;
                }
            }

            if (!admitBeforeBlocking || Admitted is null)
            {
                Admitted = runnerResolver().TryAdmitToolPhase(() => Committed = true);
            }

            _ = Started.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved = true;
                throw;
            }

            CompletedNaturally = true;
            return "spoken naturally";
        }
    }

    /// <summary>
    /// Tool that attempts the runner's admission transaction exactly once while invoked, recording whether the
    /// transaction was granted and whether its commit ran, for phase-policy registration coverage.
    /// </summary>
    private sealed class AdmissionProbingTool(Func<AgentSessionRunner> runnerResolver, string? toolName = null)
    {
        public const string ProbingToolName = "probe_arbitrated_action";

        public bool? Admitted
        {
            get;
            private set;
        }

        public bool Committed
        {
            get;
            private set;
        }

        public AIFunction Function
            => AIFunctionFactory.Create(
                (string speech) => Invoke(speech),
                toolName ?? ProbingToolName);

        private string Invoke(string speech)
        {
            _ = speech;
            Admitted = runnerResolver().TryAdmitToolPhase(() => Committed = true);
            return "probed";
        }
    }

    private sealed class ObservingInvalidResponseRecoveryPolicy(
        int consecutiveFailureBudget = 3,
        TimeSpan? backoffDelay = null) : IInvalidResponseRecoveryPolicy
    {
        private readonly InvalidResponseRecoveryPolicy _inner = new(
            consecutiveFailureBudget,
            [backoffDelay ?? Timeout.InfiniteTimeSpan]);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int BackoffCallCount
        {
            get;
            private set;
        }

        public int ConsecutiveFailureBudget => _inner.ConsecutiveFailureBudget;

        public async Task BackoffAsync(int consecutiveFailureCount, CancellationToken cancellationToken)
        {
            BackoffCallCount++;
            _ = Started.TrySetResult();
            try
            {
                await _inner.BackoffAsync(consecutiveFailureCount, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _ = CancellationObserved.TrySetResult();
                throw;
            }
        }
    }

    /// <summary>Sink that always throws, proving recording containment.</summary>
    private sealed class ThrowingTranscriptSink : IAgentSessionTranscriptSink
    {
        public void Record(MindSessionCycleTranscript cycle)
            => throw new InvalidOperationException("The transcript sink failed.");
    }

    /// <summary>
    /// Logger that fails exactly when the transcript-containment warning is emitted, proving containment survives
    /// failing warning emission; every other log call is silently dropped.
    /// </summary>
    private sealed class TranscriptWarningThrowingLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains("transcript", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The warning emission failed.");
            }
        }
    }

    /// <summary>
    /// Context source that cancels node lifetime while materialising, so the cycle is cancelled after
    /// materialisation but before any provider call (provider-interaction gate).
    /// </summary>
    private sealed class LifetimeCancellingContextSource(CancellationTokenSource lifetime) : IAgentRequestContextSource
    {
        public ValueTask<AgentRequestContext> MaterialiseAsync(CancellationToken cancellationToken)
        {
            lifetime.Cancel();
            return ValueTask.FromResult(new AgentRequestContext([], [], confirmation: null));
        }

        public void Retain(object? confirmation)
        {
        }

        public void Confirm(object? confirmation)
        {
        }

        public void Discard(object? confirmation)
        {
        }
    }

    /// <summary>
    /// The runner-scoped sink gate closes with the session: after <c>End</c>, a capture attempt from an abandoned
    /// continuation is a contained no-op that never reaches the inner sink.
    /// </summary>
    [Fact]
    public void SessionScopedTranscriptSink_AfterEnd_ContainsLaterCapturesAsNoOps()
    {
        RecordingTranscriptSink inner = new();
        SessionScopedTranscriptSink gate = new(inner);
        MindSessionCycleTranscript cycle = new()
        {
            CycleIndex = 1,
            StartedAt = DateTimeOffset.Now,
            Instructions = string.Empty,
            RequestMessages = [],
            RequestOptions = new MindTranscriptRequestOptions(null, "RequiredChatToolMode", []),
        };

        gate.Record(cycle);
        gate.End();
        gate.Record(cycle);

        MindSessionCycleTranscript recorded = Assert.Single(inner.Records);
        Assert.Equal(1, recorded.CycleIndex);
    }

    private sealed class RecordingTranscriptSink : IAgentSessionTranscriptSink
    {
        public List<MindSessionCycleTranscript> Records { get; } = [];

        public void Record(MindSessionCycleTranscript cycle) => Records.Add(cycle);
    }

    private sealed class RecordingContextSource : IAgentRequestContextSource
    {
        public int MaterialisationCount
        {
            get;
            private set;
        }

        public List<int> Confirmed
        {
            get;
        } = [];

        public List<int> Discarded
        {
            get;
        } = [];

        public List<int> RetainedDelivery
        {
            get;
        } = [];

        /// <summary>Whether every materialisation also delivers a synthetic exchange.</summary>
        public bool DeliverSyntheticExchange
        {
            get;
            set;
        }

        public ValueTask<AgentRequestContext> MaterialiseAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = MaterialisationCount++;
            // By default only the fresh scene-status suffix renders last; the opt-in flag adds one
            // synthetic delivery exchange per materialisation in the distinct call-ID namespace.
            if (!DeliverSyntheticExchange)
            {
                return ValueTask.FromResult(new AgentRequestContext(
                    [],
                    [new ChatMessage(ChatRole.User, $"scene:{index}")],
                    index));
            }

            string callId = SyntheticSceneUpdateExchange.FormatCallId(index + 1);
            return ValueTask.FromResult(new AgentRequestContext(
                [
                    new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(callId, SyntheticSceneUpdateExchange.DeliveryToolName)]),
                    new ChatMessage(ChatRole.Tool, [new FunctionResultContent(callId, $"delivered:{index}")]),
                ],
                [new ChatMessage(ChatRole.User, $"scene:{index}")],
                index));
        }

        public void Retain(object? confirmation) => RetainedDelivery.Add(Assert.IsType<int>(confirmation));

        public void Confirm(object? confirmation) => Confirmed.Add(Assert.IsType<int>(confirmation));

        public void Discard(object? confirmation) => Discarded.Add(Assert.IsType<int>(confirmation));
    }

    /// <summary>Context source retaining a fixed set of synthetic exchange messages exactly once.</summary>
    private sealed class RetainingContextSource(IReadOnlyList<ChatMessage> transcriptMessages)
        : IAgentRequestContextSource
    {
        private int _materialisationCount;

        public int RetainedCount
        {
            get;
            private set;
        }

        public ValueTask<AgentRequestContext> MaterialiseAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ChatMessage> delivery = _materialisationCount++ == 0
                ? transcriptMessages
                : [];
            return ValueTask.FromResult(new AgentRequestContext(
                delivery,
                [new ChatMessage(ChatRole.User, "scene")],
                confirmation: null));
        }

        public void Retain(object? confirmation) => RetainedCount++;

        public void Confirm(object? confirmation)
        {
        }

        public void Discard(object? confirmation)
        {
        }
    }

    private sealed class ContinuationContextSource : IAgentRequestContextSource
    {
        private bool _awaitingConfirmation;

        public bool Presented => _awaitingConfirmation || Settled;

        public bool Settled
        {
            get;
            private set;
        }

        public int ConfirmCount
        {
            get;
            private set;
        }

        public int DiscardCount
        {
            get;
            private set;
        }

        public ValueTask<AgentRequestContext> MaterialiseAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _awaitingConfirmation = true;
            return ValueTask.FromResult(new AgentRequestContext([], [], new object()));
        }

        public void Retain(object? confirmation)
        {
        }

        public void Confirm(object? confirmation)
        {
            Assert.NotNull(confirmation);
            Assert.True(_awaitingConfirmation);
            _awaitingConfirmation = false;
            Settled = true;
            ConfirmCount++;
        }

        public void Discard(object? confirmation)
        {
            Assert.NotNull(confirmation);
            _awaitingConfirmation = false;
            DiscardCount++;
        }
    }

    private sealed class ScriptedSessionClient(params Func<CancellationToken, Task<ChatResponse>>[] steps)
        : IChatClient
    {
        private readonly Queue<Func<CancellationToken, Task<ChatResponse>>> _steps = new(steps);

        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

        public List<ChatOptions> Options { get; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add([.. messages]);
            Options.Add(Assert.IsType<ChatOptions>(options));
            return _steps.Count == 0
                ? throw new InvalidOperationException("The scripted session client ran out of scripted steps.")
                : _steps.Dequeue()(cancellationToken);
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

    private sealed class CapturingLoggerFactory(LogLevel minimumLevel) : ILoggerFactory
    {
        private readonly List<CapturedLogEntry> _entries = [];

        public IReadOnlyList<CapturedLogEntry> Entries => _entries;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName)
            => new CapturingLogger(categoryName, minimumLevel, _entries);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(
        string categoryName,
        LogLevel minimumLevel,
        List<CapturedLogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimumLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                entries.Add(new CapturedLogEntry(categoryName, logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed record CapturedLogEntry(string CategoryName, LogLevel Level, string Message);
}
