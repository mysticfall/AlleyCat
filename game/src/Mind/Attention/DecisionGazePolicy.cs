using System.Text.Json;
using AlleyCat.Mind.AI.Decision;

namespace AlleyCat.Mind.Attention;

/// <summary>
/// One adapter-resolved cue candidate. <see cref="IsValid"/> represents resolution and authored enablement; the
/// policy applies no semantic, visibility, or geometry filters.
/// </summary>
/// <typeparam name="TTarget">Opaque target value that a caller can map to its concrete gaze target.</typeparam>
public sealed record AttentionGazeTargetCandidate<TTarget>(
    string SubjectFullId,
    string CueKey,
    int CueOrder,
    TTarget Target,
    double Attention,
    double Prominence,
    bool IsValid)
    where TTarget : notnull;

/// <summary>Describes the one optional target-assignment action required after a policy evaluation.</summary>
public enum AttentionGazeTargetAction
{
    /// <summary>No target assignment is required.</summary>
    None,

    /// <summary>Assign the accompanying target.</summary>
    SetLookTarget,

    /// <summary>Clear the current target and allow the presentation fallback to take effect.</summary>
    ClearLookTarget,
}

/// <summary>One unambiguous target-assignment decision for an adapter.</summary>
/// <typeparam name="TTarget">Opaque target value supplied by the corresponding candidate.</typeparam>
public readonly record struct AttentionGazeTargetDecision<TTarget>
    where TTarget : notnull
{
    private AttentionGazeTargetDecision(AttentionGazeTargetAction action, TTarget? target)
    {
        Action = action;
        Target = target;
    }

    /// <summary>Gets the required adapter action.</summary>
    public AttentionGazeTargetAction Action
    {
        get;
    }

    /// <summary>Gets the target to assign when <see cref="Action"/> is <see cref="AttentionGazeTargetAction.SetLookTarget"/>.</summary>
    public TTarget? Target
    {
        get;
    }

    internal static AttentionGazeTargetDecision<TTarget> None() => new(AttentionGazeTargetAction.None, default);

    internal static AttentionGazeTargetDecision<TTarget> Set(TTarget target)
        => new(AttentionGazeTargetAction.SetLookTarget, target);

    internal static AttentionGazeTargetDecision<TTarget> Clear()
        => new(AttentionGazeTargetAction.ClearLookTarget, default);
}

/// <summary>Shared model-facing text helpers for decision-gaze composition.</summary>
internal static class GazePromptText
{
    /// <summary>
    /// The separator encoding a subject-and-cue option value: <c>char:x#face</c>. Canonical full IDs never
    /// contain it, and cue keys containing it are never offered, so the value always parses unambiguously at the
    /// first separator.
    /// </summary>
    public const char CueValueSeparator = '#';

    /// <summary>Renders canonical IDs as a comma-separated backticked list (prose identity).</summary>
    public static string JoinBackticked(IReadOnlyList<string>? fullIds)
        => fullIds is null || fullIds.Count == 0
            ? string.Empty
            : string.Join(", ", fullIds.Select(fullId => $"`{fullId}`"));

    /// <summary>Encodes one subject-and-cue pair as its exact model-facing option value.</summary>
    public static string EncodeCueValue(string subjectFullId, string cueKey)
        => $"{subjectFullId}{CueValueSeparator}{cueKey}";

    /// <summary>
    /// Parses one encoded subject-and-cue option value at its first separator; both parts must be non-empty.
    /// </summary>
    public static bool TryParseCueValue(string value, out string subjectFullId, out string cueKey)
    {
        subjectFullId = string.Empty;
        cueKey = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        int separatorIndex = value.IndexOf(CueValueSeparator);
        if (separatorIndex <= 0 || separatorIndex >= value.Length - 1)
        {
            return false;
        }

        subjectFullId = value[..separatorIndex];
        cueKey = value[(separatorIndex + 1)..];
        return true;
    }
}

/// <summary>Why one gaze evaluation ran; every non-cadence kind may carry character context.</summary>
internal enum GazeEvaluationTriggerKind
{
    /// <summary>Periodic <c>_Process</c> cadence boundary.</summary>
    Cadence,

    /// <summary>The owner's speak tool resolved valid declared recipients (pre-admission intention).</summary>
    SpeakInvoked,

    /// <summary>The owner's own speaking window closed.</summary>
    OwnSpeechEnded,

    /// <summary>An attended speaker's speech segment started or resumed.</summary>
    AttendedSpeakerStarted,

    /// <summary>An attended speaker's speaking window closed.</summary>
    AttendedSpeakerEnded,
}

/// <summary>One evaluation trigger with optional canonical character context, latest nudge wins.</summary>
/// <param name="Kind">Why the evaluation was requested.</param>
/// <param name="ContextCharacterFullIds">Canonical character IDs the trigger is about, when it carries any.</param>
internal sealed record GazeEvaluationTrigger(
    GazeEvaluationTriggerKind Kind,
    IReadOnlyList<string>? ContextCharacterFullIds = null)
{
    /// <summary>The trigger kind that carries no nudge context.</summary>
    public static GazeEvaluationTrigger Cadence { get; } = new(GazeEvaluationTriggerKind.Cadence);

    /// <summary>Gets the free-form diagnostics token for this trigger kind.</summary>
    public string Token => Kind switch
    {
        GazeEvaluationTriggerKind.Cadence => "Cadence",
        GazeEvaluationTriggerKind.SpeakInvoked => "SpeakInvoked",
        GazeEvaluationTriggerKind.OwnSpeechEnded => "OwnSpeechEnded",
        GazeEvaluationTriggerKind.AttendedSpeakerStarted => "AttendedSpeakerStarted",
        GazeEvaluationTriggerKind.AttendedSpeakerEnded => "AttendedSpeakerEnded",
        _ => Kind.ToString(),
    };
}

/// <summary>What the owning character is currently doing with speech.</summary>
internal enum GazeOwnActionKind
{
    /// <summary>No speaking and no attended speaker.</summary>
    Idle,

    /// <summary>Speaking (or about to speak) to declared recipients.</summary>
    SpeakingTo,

    /// <summary>Listening to an attended speaker.</summary>
    Hearing,
}

/// <summary>One own-action observation attached to a gaze evaluation.</summary>
/// <param name="Kind">What the owner is doing.</param>
/// <param name="CharacterFullIds">Canonical character IDs the action involves, when it carries any.</param>
internal sealed record GazeOwnAction(GazeOwnActionKind Kind, IReadOnlyList<string>? CharacterFullIds = null)
{
    /// <summary>The action that carries no character context.</summary>
    public static GazeOwnAction IdleAction { get; } = new(GazeOwnActionKind.Idle);

    /// <summary>Renders the model-facing own-action phrase.</summary>
    public string Describe()
    {
        return Kind switch
        {
            GazeOwnActionKind.Idle => "idle",
            GazeOwnActionKind.SpeakingTo => $"speaking_to: {GazePromptText.JoinBackticked(CharacterFullIds)}",
            GazeOwnActionKind.Hearing => $"hearing: {GazePromptText.JoinBackticked(CharacterFullIds)} (attended speaker)",
            _ => Kind.ToString(),
        };
    }
}

/// <summary>One cue-level, character-anchored gaze candidate: the model picks the character and the cue.</summary>
/// <param name="SubjectFullId">Canonical subject identity.</param>
/// <param name="CueKey">The cue's authored ID, unique within the subject and free of the value separator.</param>
/// <param name="Attention">Decayed attention value for the subject.</param>
/// <param name="Prominence">The cue's authored selection prominence.</param>
/// <param name="CueDescription">The cue's rendered description, or null when blank or unavailable; the cue kind
/// word is the criteria fallback.</param>
internal sealed record GazeCueCandidate(
    string SubjectFullId,
    string CueKey,
    double Attention,
    double Prominence,
    string? CueDescription = null)
{
    /// <summary>Gets the exact model-facing option value encoding this subject-and-cue pair.</summary>
    public string Value => GazePromptText.EncodeCueValue(SubjectFullId, CueKey);
}

/// <summary>What one completed evaluation decided.</summary>
internal enum GazeDecisionKind
{
    /// <summary>Look at the chosen subject's chosen cue; the adapter re-validates and applies it.</summary>
    ChooseCue,

    /// <summary>Nothing in particular; clear the gaze target.</summary>
    None,

    /// <summary>Every failure mode: keep the current target unchanged.</summary>
    Failure,

    /// <summary>The evaluation was cancelled (node exit); apply nothing.</summary>
    Cancelled,
}

/// <summary>One resolved gaze decision with its safe failure detail when contained.</summary>
internal sealed record GazeDecision(GazeDecisionKind Kind, string? CueValue, string? Failure)
{
    /// <summary>Creates a cue decision carrying the exact encoded subject-and-cue option value.</summary>
    public static GazeDecision ChooseCue(string cueValue)
        => new(GazeDecisionKind.ChooseCue, cueValue, null);

    /// <summary>Creates a nothing-in-particular decision.</summary>
    public static GazeDecision NoneDecision() => new(GazeDecisionKind.None, null, null);

    /// <summary>Creates a contained failure decision that keeps the current target.</summary>
    public static GazeDecision Failed(string failure) => new(GazeDecisionKind.Failure, null, failure);

    /// <summary>Creates a cancelled decision that applies nothing.</summary>
    public static GazeDecision CancelledDecision() => new(GazeDecisionKind.Cancelled, null, null);
}

/// <summary>One completed evaluation's decision plus the verbatim dispatch material and timings.</summary>
/// <param name="Decision">The resolved decision.</param>
/// <param name="Confidence">Provider confidence when present; null when omitted or on failure.</param>
/// <param name="CompositionMilliseconds">Evidence and question composition time.</param>
/// <param name="DecisionMilliseconds">Decision round-trip time.</param>
/// <param name="EvidenceCharacters">Serialised evidence payload length.</param>
/// <param name="Evidence">The evidence JSON exactly as dispatched, or null when composition failed.</param>
/// <param name="Questions">Every dispatched question's name and verbatim instructions.</param>
internal sealed record GazeEvaluationResult(
    GazeDecision Decision,
    double? Confidence,
    long CompositionMilliseconds,
    long DecisionMilliseconds,
    int EvidenceCharacters,
    JsonElement? Evidence,
    IReadOnlyList<DecisionPayloadQuestion> Questions);

/// <summary>
/// Composes cue-level, character-anchored candidates from adapter-resolved cue candidates: eligibility filtering,
/// deterministic per-subject cue selection under bounded caps, and a stable subject order.
/// </summary>
internal static class GazeCueCandidates
{
    /// <summary>
    /// The maximum cues offered per subject: the subject's cues by prominence
    /// descending then cue order ascending.
    /// </summary>
    internal const int MaximumCuesPerSubject = 3;

    /// <summary>The maximum cue candidates offered in total, keeping the question lean.</summary>
    internal const int MaximumCueCandidates = 12;

    /// <summary>
    /// Groups eligible cue candidates by subject, orders each subject's cues by (prominence descending, cue order
    /// ascending) capped at <see cref="MaximumCuesPerSubject" />, orders subjects attention descending then full ID
    /// ordinal ascending, and truncates the flattened result at <see cref="MaximumCueCandidates" />.
    /// </summary>
    public static IReadOnlyList<GazeCueCandidate> Compose<TTarget>(
        IReadOnlyList<AttentionGazeTargetCandidate<TTarget>> cueCandidates)
        where TTarget : notnull
    {
        ArgumentNullException.ThrowIfNull(cueCandidates);

        Dictionary<string, List<AttentionGazeTargetCandidate<TTarget>>> bySubject = new(StringComparer.Ordinal);
        for (int index = 0; index < cueCandidates.Count; index++)
        {
            AttentionGazeTargetCandidate<TTarget> candidate = cueCandidates[index]
                ?? throw new ArgumentException($"Candidate at index {index} cannot be null.", nameof(cueCandidates));
            if (!IsEligible(candidate))
            {
                continue;
            }

            if (!bySubject.TryGetValue(candidate.SubjectFullId, out List<AttentionGazeTargetCandidate<TTarget>>? cues))
            {
                cues = [];
                bySubject[candidate.SubjectFullId] = cues;
            }

            cues.Add(candidate);
        }

        List<string> subjects = [.. bySubject.Keys];
        subjects.Sort((left, right) =>
        {
            double leftAttention = bySubject[left][0].Attention;
            double rightAttention = bySubject[right][0].Attention;
            int attentionComparison = rightAttention.CompareTo(leftAttention);
            return attentionComparison != 0
                ? attentionComparison
                : string.CompareOrdinal(left, right);
        });

        List<GazeCueCandidate> composed = new(Math.Min(MaximumCueCandidates, cueCandidates.Count));
        foreach (string subject in subjects)
        {
            List<AttentionGazeTargetCandidate<TTarget>> cues = bySubject[subject];
            cues.Sort(static (left, right) =>
            {
                int prominenceComparison = right.Prominence.CompareTo(left.Prominence);
                return prominenceComparison != 0 ? prominenceComparison : left.CueOrder.CompareTo(right.CueOrder);
            });

            int taken = 0;
            foreach (AttentionGazeTargetCandidate<TTarget> cue in cues)
            {
                if (taken >= MaximumCuesPerSubject || composed.Count >= MaximumCueCandidates)
                {
                    break;
                }

                composed.Add(new GazeCueCandidate(subject, cue.CueKey, cue.Attention, cue.Prominence));
                taken++;
            }

            if (composed.Count >= MaximumCueCandidates)
            {
                break;
            }
        }

        return composed;
    }

    private static bool IsEligible<TTarget>(AttentionGazeTargetCandidate<TTarget> candidate)
        where TTarget : notnull
        => candidate.IsValid
            && candidate.Target is not null
            && !candidate.CueKey.Contains(GazePromptText.CueValueSeparator)
            && double.IsFinite(candidate.Attention)
            && candidate.Attention >= 0d
            && double.IsFinite(candidate.Prominence)
            && candidate.Prominence > 0d;
}

/// <summary>
/// Decision-model-driven gaze policy: composes one lean choice question over character-anchored candidates,
/// contributes it to the shared evaluation, and validates the answer into a contained decision. The model
/// picks a cue or <c>none</c>; target revalidation stays adapter-side.
/// </summary>
/// <remarks>
/// Every failure mode — typed decision failures, refusals, malformed, missing, or unknown answers — resolves to a
/// <see cref="GazeDecisionKind.Failure"/> decision that keeps the current target; only caller cancellation
/// propagates. The policy never throws for provider-side causes and never touches Godot state, so callers may drive
/// it from a Godot node's process callback.
/// </remarks>
internal static class DecisionGazePolicy
{
    /// <summary>Model-facing identity of the gaze choice question.</summary>
    internal const string QuestionName = "gaze_target";

    /// <summary>The fixed option value for looking at nothing in particular.</summary>
    internal const string NoneOptionValue = "none";

    internal static SceneDecisionGroup PrepareGroup(IReadOnlyList<GazeCueCandidate> candidates,
        GazeOwnAction ownAction, GazeEvaluationTrigger trigger, Action<GazeEvaluationResult> apply, CancellationToken lifetime = default) => new(
        subject => [ComposeQuestion(subject, candidates, ownAction, trigger)],
        receipt =>
        {
            double? confidence = null;
            GazeDecision decision = receipt.Failure is { } failure ? GazeDecision.Failed(failure)
                : ResolveDecision(candidates, receipt.Answers, out confidence);
            apply(new(decision, confidence, receipt.CompositionMs, receipt.DecisionMs,
                receipt.Evidence?.GetRawText().Length ?? 0, receipt.Evidence, receipt.Questions));
        }, lifetime);

    private static GazeDecision ResolveDecision(IReadOnlyList<GazeCueCandidate> candidates,
        IReadOnlyDictionary<string, DecisionAnswer> answers, out double? confidence)
    {
        GazeDecision decision;
        confidence = null;
        if (!answers.TryGetValue(QuestionName, out DecisionAnswer? answer) || answer is null)
        {
            decision = GazeDecision.Failed("missing answer");
        }
        else if (answer is DecisionRefusal)
        {
            decision = GazeDecision.Failed("refusal");
        }
        else if (answer is not ChoiceAnswer choice)
        {
            decision = GazeDecision.Failed("unexpected answer kind");
        }
        else
        {
            confidence = choice.Confidence;
            decision = choice.Value switch
            {
                NoneOptionValue => GazeDecision.NoneDecision(),
                var value when candidates.Any(candidate => candidate.Value == value)
                    => GazeDecision.ChooseCue(choice.Value),
                _ => GazeDecision.Failed("unknown choice value"),
            };
        }

        return decision;
    }

    private static ChoiceQuestion ComposeQuestion(string subject, IReadOnlyList<GazeCueCandidate> candidates,
        GazeOwnAction ownAction, GazeEvaluationTrigger trigger)
    {
        List<DecisionOption> options = new(candidates.Count + 1);
        foreach (GazeCueCandidate candidate in OrderCandidates(candidates))
        {
            options.Add(new DecisionOption(candidate.Value, DescribeCueCandidate(candidate)));
        }

        options.Add(new DecisionOption(
            NoneOptionValue,
            "nothing in particular — no one deserves attention right now."));
        return new ChoiceQuestion(QuestionName, ComposeInstructions(subject, ownAction, trigger), options.AsReadOnly());
    }

    /// <summary>
    /// Orders cue candidates exactly as composed — subjects attention descending then full ID ordinal, cues
    /// prominence descending then cue order ascending — so the model-facing option order is deterministic and
    /// matches the evidence regardless of the caller's composition order.
    /// </summary>
    private static IEnumerable<GazeCueCandidate> OrderCandidates(IReadOnlyList<GazeCueCandidate> candidates)
        => candidates
            .OrderByDescending(static candidate => candidate.Attention)
            .ThenBy(static candidate => candidate.SubjectFullId, StringComparer.Ordinal)
            .ThenByDescending(static candidate => candidate.Prominence)
            .ThenBy(static candidate => candidate.CueKey, StringComparer.Ordinal);

    /// <summary>
    /// Renders one cue option's criteria: the exact return value once, a short cue label with its description or
    /// kind word, and the weak attention/prominence hints in parentheses.
    /// </summary>
    private static string DescribeCueCandidate(GazeCueCandidate candidate)
    {
        string detail = string.IsNullOrWhiteSpace(candidate.CueDescription)
            ? candidate.CueKey
            : candidate.CueDescription!;
        return $"`{candidate.Value}` — {candidate.CueKey}: {detail} "
            + $"(attention {candidate.Attention:0.##}, prominence {candidate.Prominence:0.00})";
    }

    private static string ComposeInstructions(string subject, GazeOwnAction ownAction, GazeEvaluationTrigger trigger)
    {
        string context = DescribeContextSentence(ownAction, trigger) ?? string.Empty;
        return $"You are playing `{subject}` in an interactive roleplay scene. "
            + $"You are deciding where `{subject}` should look. "
            + context
            + $"Choose the most natural place `{subject}` would put their eyes right now — consider who "
            + "is speaking or being addressed, what just happened, and the scene's premise in the context — from "
            + $"the offered character cues, or `{NoneOptionValue}`. Gazes naturally wander: resting on the face of "
            + "whoever is speaking or being addressed is usual, and holding one fixed spot for a long time is "
            + "unusual. The attention and prominence numbers are weak situational hints, never a ranking — "
            + $"attention reflects how much `{subject}` has noticed that character lately, prominence "
            + "how visually striking that detail is — so let the circumstances decide, not the numbers. "
            + $"`{NoneOptionValue}` — nothing in particular — is a valid, common choice; do not stare.";
    }

    /// <summary>
    /// The one lean context sentence: trigger-specific first (freshest signal), otherwise the standing own action.
    /// </summary>
    private static string? DescribeContextSentence(GazeOwnAction ownAction, GazeEvaluationTrigger trigger)
        => trigger switch
        {
            { Kind: GazeEvaluationTriggerKind.SpeakInvoked, ContextCharacterFullIds: { Count: > 0 } recipients }
                => $"You are about to speak to {GazePromptText.JoinBackticked(recipients)}. ",
            { Kind: GazeEvaluationTriggerKind.AttendedSpeakerEnded, ContextCharacterFullIds: { Count: > 0 } heard }
                => $"You have just heard {GazePromptText.JoinBackticked(heard)} finish speaking. ",
            { Kind: GazeEvaluationTriggerKind.OwnSpeechEnded } => "You have just finished speaking. ",
            _ => ownAction switch
            {
                { Kind: GazeOwnActionKind.SpeakingTo, CharacterFullIds: { Count: > 0 } addressed }
                    => $"You are currently speaking to {GazePromptText.JoinBackticked(addressed)}. ",
                { Kind: GazeOwnActionKind.Hearing, CharacterFullIds: { Count: > 0 } speaker }
                    => $"You are currently listening to {GazePromptText.JoinBackticked(speaker)}, who is speaking. ",
                _ => null,
            },
        };

}
