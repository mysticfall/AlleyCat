using Godot;
using Microsoft.Extensions.Logging;

namespace AlleyCat.Mind.AI.Tool;

/// <summary>
/// Read-only zero-argument visual-context tool that captures one fresh still image of what the calling NPC
/// currently sees through its own eyes. The subject binds at AgenticMind composition through
/// the trusted session context: the rig resolves through <see cref="Vision.IHasVision" /> from the
/// subject's own components, and the single <see cref="Vision.IVision.CaptureImage" /> call honours
/// Bounded, side-effect-free one-shot contract. Failures are contained error results.
/// </summary>
[Tool]
[GlobalClass]
public sealed partial class CaptureViewTool : AgentTool
{
    /// <summary>Model-facing name of the production view-capture tool.</summary>
    internal const string ProductionToolName = "capture_view";

    /// <summary>The shipped model-facing description: zero-argument, self-bound, read-only, ephemeral.</summary>
    internal const string ProductionToolDescription =
        "Capture one fresh still image of what you currently see through your own eyes, from your own current "
        + "position and gaze. Takes no arguments: the view always comes from your own vision rig, and every call "
        + "captures a new frame — nothing is cached between calls. Returns the captured image with its capture "
        + "time. Capturing observes nothing, publishes no percepts, and changes nothing about you or the scene. A "
        + "character with no vision rig, or a failed capture, returns an error result instead of an image. The "
        + "image is ephemeral: after your next scheduling turn it is replaced in your context by a short textual "
        + "record of the capture, so capture a fresh view whenever you need current visuals.";

    private readonly ILogger<CaptureViewTool>? _logger;

    /// <summary>
    /// Creates a view-capture tool with the default model-facing metadata for editor authoring.
    /// </summary>
    public CaptureViewTool()
    {
        ToolName = ProductionToolName;
        ToolDescription = ProductionToolDescription;
    }

    /// <summary>
    /// Creates a view-capture tool bound at the AgenticMind composition boundary. The optional
    /// logger receives complete internal failure detail that must never reach the model.
    /// </summary>
    internal CaptureViewTool(ILogger<CaptureViewTool>? logger = null) : this()
    {
        _logger = logger;
    }

    /// <inheritdoc />
    protected override Delegate CreateDelegate() => CaptureView;

    private async ValueTask<AgentToolResult> CaptureView(
        ScenarioContext context,
        CancellationToken cancellationToken = default)
    {
        VisualContextCaptureOutcome outcome = await VisualContextCapture.TryCaptureViewAsync(
            context.Character,
            Session?.Clock,
            cancellationToken);
        return outcome.Image is { } image
            ? new AgentToolResult(
                await ComposeDeliveredMessageAsync("View delivered", image, context, cancellationToken),
                image: image)
            : ComposeFailedResult(outcome.Failure);
    }

    /// <summary>
    /// Composes the delivered-capture message: the factual capture record plus the observed-character
    /// look-direction descriptors inline and the visible cues' descriptions as one labelled list — the captured
    /// frame resumes on the Godot thread, and every descriptor derivation is fully contained: a failure never
    /// degrades the delivered image result.
    /// </summary>
    private async Task<string> ComposeDeliveredMessageAsync(
        string prefix,
        VisualContextImage image,
        ScenarioContext context,
        CancellationToken cancellationToken)
    {
        string message = $"{prefix}: {image.DescribeCapture()}.";
        try
        {
            message = VisualContextGaze.AppendSubjectHeadDirection(message, context.Character);
            return await VisibleCueDescriptions.AppendToMessageAsync(
                message,
                context.Character,
                context.SceneContext,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(
                exception,
                "Composing the view descriptors for subject '{SubjectId}' failed; the delivered capture result is unaffected.",
                context.Character.FullId);
            return message;
        }
    }

    private AgentToolResult ComposeFailedResult(string? failure)
    {
        _logger?.LogWarning(
            "The capture_view tool failed to capture visual context for subject '{SubjectId}': {Failure}.",
            Session?.Context.Character.FullId,
            failure ?? "the capture failed");
        return new AgentToolResult(
            $"View capture unavailable: {failure ?? "the capture failed"}. No image was returned. Nothing about "
            + "the scene or your session changed; a later call may succeed.");
    }
}
