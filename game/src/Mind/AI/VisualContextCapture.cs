using AlleyCat.Character;
using AlleyCat.Core;
using AlleyCat.Core.Time;
using AlleyCat.Scene.MiniMap;
using AlleyCat.Vision;
using Godot;

namespace AlleyCat.Mind.AI;

/// <summary>
/// One visual-context capture outcome: either the generated image payload, or a contained
/// failure description the caller presents as an error tool result or a logged omission — never both, never
/// neither.
/// </summary>
internal readonly record struct VisualContextCaptureOutcome(VisualContextImage? Image, string? Failure)
{
    /// <summary>Creates a failed outcome carrying its contained failure description.</summary>
    public static VisualContextCaptureOutcome Failed(string failure) => new(null, failure);
}

/// <summary>
/// Shared subject-bound capture routines of visual context, used by both the <c>tools</c>-mode tools and
/// the <c>auto</c>-mode request-context captures under identical contracts: the minimap is
/// always centred on the subject's live world position with the renderer's documented default inclusion distance
/// and the fixed gold <c>*You*</c> marker override keyed by the subject's resolved <see cref="IIdentifiable.FullId" />;
/// the view is exactly one fresh <see cref="IVision.CaptureImage" /> frame from the subject's own
/// rig. Every failure is contained here: the outcome describes it and nothing throws except
/// cancellation.
/// </summary>
internal static class VisualContextCapture
{
    /// <summary>
    /// The fixed documented gold highlight colour of the subject's own minimap marker: CSS gold
    /// <c>#ffd700</c>, recolouring every primitive of the subject's marker — shapes and label glyphs alike.
    /// </summary>
    internal const string SubjectHighlightGoldHtml = "ffd700";

    /// <summary>
    /// The fixed label text replacing both label flavours of the subject's own minimap marker: the
    /// literal string <c>*You*</c>, asterisks included.
    /// </summary>
    internal const string SubjectHighlightLabel = "*You*";

    /// <summary>The gold colour value of <see cref="SubjectHighlightGoldHtml" />.</summary>
    internal static readonly Color SubjectHighlightColour = Color.FromHtml(SubjectHighlightGoldHtml);

    /// <summary>The per-request bounding margin the composed minimap settings carry: 0.25
    /// metres on every side of the content bounds — a small breathing border keeping the self-centred subject,
    /// its neighbours and their labels clear of the image edge — never model-settable.</summary>
    internal const float MarginMetres = 0.25f;

    /// <summary>The fixed minimap output width the composed settings pin: 512 pixels, portrait;
    /// never model-settable.</summary>
    internal const int MinimapWidthPixels = 512;

    /// <summary>The fixed minimap output height the composed settings pin: 1024 pixels, portrait;
    /// never model-settable.</summary>
    internal const int MinimapHeightPixels = 1024;

    /// <summary>
    /// The fixed per-request grid minimum pixel spacing the composed settings pin:
    /// 40 pixels instead of the renderer's 64-pixel default, chosen so unchanged adaptive 1-2-5 step
    /// rule resolves to a 1 m grid at the AI framing — at the agent-navigation reference framing (about
    /// 54 px/m inside the label gutters) the step is 1 m rather than 2 m — making coordinates legible for the
    /// coordinate navigation tools. Never model-settable.
    /// </summary>
    internal const float GridMinimumSpacingPixels = 40f;

    /// <summary>
    /// Composes the minimap render settings of one subject: the fixed per-request margin
    /// <see cref="MarginMetres" /> and the fixed documented 512×1024 portrait output dimensions
    /// (<see cref="MinimapWidthPixels" /> × <see cref="MinimapHeightPixels" />), the fixed 1 m grid override
    /// <see cref="GridMinimumSpacingPixels" />, plus the marker override keyed
    /// by the subject's resolved <see cref="IIdentifiable.FullId" /> with the fixed documented gold colour and the
    /// literal <c>*You*</c> label text; every other setting stays unset so the renderer's documented service
    /// defaults apply — the inclusion distance is never caller-settable.
    /// </summary>
    internal static MiniMapRenderSettings ComposeMinimapSettings(string subjectFullId)
        => new(
            MarginMetres: MarginMetres,
            Width: MinimapWidthPixels,
            Height: MinimapHeightPixels,
            GridMinimumSpacingPixels: GridMinimumSpacingPixels,
            MarkerOverrides: new Dictionary<string, MiniMapMarkerOverride>
            {
                [subjectFullId] = new(SubjectHighlightColour, SubjectHighlightLabel),
            });

    /// <summary>
    /// Reads the subject's live world position at call time as the minimap centre's X/Z plane coordinates:
    /// the transform is read fresh, never cached, so the map follows the subject's current
    /// position at invocation.
    /// </summary>
    internal static Vector2 ReadLiveCentre(ISpatial subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return new Vector2(subject.GlobalTransform.Origin.X, subject.GlobalTransform.Origin.Z);
    }

    /// <summary>
    /// Renders the subject-centred minimap through a concrete renderer: the centre is the subject's
    /// live world position, the inclusion distance is the renderer's documented default, and the request carries
    /// the gold <c>*You*</c> override. Failures — including renderer failures and a subject outside the scene —
    /// are contained.
    /// </summary>
    internal static VisualContextCaptureOutcome TryRenderMinimap(
        MiniMapRenderer renderer,
        ICharacter subject,
        IGameClock? clock)
        => TryRenderMinimap(
            renderer.Render,
            renderer.Defaults.MaximumDistance,
            subject,
            clock);

    /// <summary>
    /// Core minimap capture over an injectable render call: unit coverage drives the failure contracts through
    /// synthetic render outcomes, while production and integration paths exercise the real renderer. The PNG
    /// payload records the live centre and the renderer's default inclusion radius as the captured area, with the
    /// game time of the capture (the record a later placeholder replaces the image with).
    /// </summary>
    internal static VisualContextCaptureOutcome TryRenderMinimap(
        Func<Vector2, MiniMapRenderSettings, MiniMapRenderResult> render,
        float inclusionDistanceMetres,
        ICharacter subject,
        IGameClock? clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(subject);

        try
        {
            Vector2 centre = ReadLiveCentre(subject);
            if (!centre.IsFinite())
            {
                return VisualContextCaptureOutcome.Failed(
                    "the subject's current world position is not available");
            }

            MiniMapRenderResult result = render(centre, ComposeMinimapSettings(subject.FullId));
            if (result.Status != MiniMapRenderStatus.Ready || result.Image is null)
            {
                return VisualContextCaptureOutcome.Failed(DescribeRenderFailure(result));
            }

            byte[] png = result.Image.SavePngToBuffer();
            return png.Length == 0
                ? VisualContextCaptureOutcome.Failed("the rendered minimap image could not be encoded")
                : new VisualContextCaptureOutcome(
                    VisualContextImage.Minimap(
                        png,
                        centre.X,
                        centre.Y,
                        radiusMetres: inclusionDistanceMetres,
                        gameTimeSeconds: clock?.NowSeconds ?? 0d),
                    null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return VisualContextCaptureOutcome.Failed(exception.Message);
        }
    }

    /// <summary>
    /// Captures exactly one fresh view frame from the subject's own vision rig: the rig resolves
    /// through <see cref="IHasVision" />, a missing rig or unconfigured camera is a contained failure, and the
    /// single <see cref="IVision.CaptureImage" /> call honours bounded, side-effect-free one-shot
    /// contract. A throwing capture is contained.
    /// </summary>
    internal static async Task<VisualContextCaptureOutcome> TryCaptureViewAsync(
        ICharacter subject,
        IGameClock? clock,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!subject.TryGetVision(out IVision? vision) || vision is null)
            {
                return VisualContextCaptureOutcome.Failed("no vision rig is configured");
            }

            if (vision.Camera is null)
            {
                return VisualContextCaptureOutcome.Failed("the vision rig has no configured camera");
            }

            Image captured = await vision.CaptureImage();
            cancellationToken.ThrowIfCancellationRequested();
            byte[] jpeg = captured.SaveJpgToBuffer();
            return jpeg.Length == 0
                ? VisualContextCaptureOutcome.Failed("the captured view image could not be encoded")
                : new VisualContextCaptureOutcome(
                    VisualContextImage.View(jpeg, clock?.NowSeconds ?? 0d),
                    null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return VisualContextCaptureOutcome.Failed(exception.Message);
        }
    }

    private static string DescribeRenderFailure(MiniMapRenderResult result)
        => result.Diagnostics.Length == 0
            ? "the minimap render failed"
            : string.Join("; ", result.Diagnostics.Select(static diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
}
