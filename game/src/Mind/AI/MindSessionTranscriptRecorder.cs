using System.Diagnostics;
using System.Globalization;
using AlleyCat.Core;
using Microsoft.Extensions.Logging;

namespace AlleyCat.Mind.AI;

/// <summary>
/// Filesystem recorder writing one self-contained Markdown transcript file per provider request cycle under
/// <c>user://logs/mind/&lt;game-run-start-timestamp&gt;/&lt;character-id&gt;/turn-NNNN.md</c>, and
/// maintaining each character folder's chronological <c>index.md</c> alongside those turn pages.
/// </summary>
/// <remarks>
/// <para>
/// The run timestamp is the sortable process-start wall-clock time latched once per process, and the run directory
/// is created lazily on the recorder's first recorded write. Turn numbering is a per-character,
/// process-wide monotonic counter that starts at one and survives mind node re-creation within the same game run.
/// Writes are sequential: the runner reports each cycle once its outcome has resolved.
/// </para>
/// <para>
/// The index derives its entries from the live cycle objects at record time — never by reparsing rendered turn
/// Markdown — and its per-character entry state is process-wide like the turn counter, so entries survive mind
/// re-creation. Index updates are serialised, rendered, and written replacement-safe under the state lock:
/// entries are neither lost nor reordered, a turn page already written stays available when its index update fails,
/// and a failed update leaves the previously written index intact.
/// </para>
/// <para>
/// Recording is fully contained: every failure is logged as a warning and never propagates into the session
/// loop. The <c>user://</c> root is resolved through an injected resolver so the recorder's logic itself stays free
/// of Godot types; only the injected default touches <c>ProjectSettings</c>.
/// </para>
/// </remarks>
internal sealed class MindSessionTranscriptRecorder : IAgentSessionTranscriptSink
{
    /// <summary>The canonical transcript root under the Godot user-data tree.</summary>
    internal const string UserRootPath = "user://logs/mind";

    /// <summary>
    /// Composes the process-wide session directory beneath the supplied root: the latched game-run-start
    /// timestamp — the one directory every per-character mind-log family groups under. Session
    /// transcripts and decision-payload dumps resolve their session directory through this single helper, so both
    /// log families can never disagree about the session directory within one game run.
    /// </summary>
    internal static string GetRunDirectory(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        return Path.Combine(rootPath, EnsureRunTimestamp());
    }

    private const string TurnFileNamePrefix = "turn-";

    private const string TurnFileNameExtension = ".md";

    private const string IndexFileName = "index.md";

    private const string IndexTemporarySuffix = ".tmp";

    private const int TurnNumberMinimumDigits = 4;

    private const string RunTimestampFormat = "yyyy-MM-dd-HH-mm-ss";

    private static readonly Lock _stateLock = new();
    private static readonly Dictionary<string, int> _nextTurnNumbers = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, List<MindTranscriptIndexItem>> _indexEntries = new(
        StringComparer.Ordinal);
    // The queue lock never covers rendering or disk I/O. A gaze completion can publish an index event
    // without competing with a long turn-page write on the Godot frame thread.
    private static readonly Lock _decisionQueueLock = new();
    private static Task _decisionWrites = Task.CompletedTask;
    private static long _indexOrder;
    private static readonly Dictionary<(string Character, string Question), string> _selectedAnswers = [];
    private static readonly HashSet<MindSessionTranscriptRecorder> _activeRecorders = [];
    private static string? _runTimestamp;
    private static string? _rootPathOverride;

    private readonly string _characterId;
    private readonly Func<string> _rootPathResolver;
    private readonly ILogger _logger;
    private volatile bool _deactivated;
    private bool _runDirectoryEnsured;

    public MindSessionTranscriptRecorder(string characterId, Func<string> rootPathResolver, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);
        ArgumentNullException.ThrowIfNull(rootPathResolver);
        ArgumentNullException.ThrowIfNull(logger);
        IdentityValidator.ValidateId(characterId, nameof(characterId));

        _characterId = characterId;
        _rootPathResolver = rootPathResolver;
        _logger = logger;
        lock (_stateLock)
        {
            _ = _activeRecorders.Add(this);
        }
    }

    /// <inheritdoc />
    public void Record(MindSessionCycleTranscript cycle)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(cycle);

            // A deactivated recorder is a contained no-op: a late continuation from an abandoned session — one
            // whose test seams were already restored — must never write, to the redirected root or the production
            // root alike.
            if (_deactivated)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(
                        "Skipped a transcript record of character '{CharacterId}' because its recorder was deactivated.",
                        _characterId);
                }

                return;
            }

            (int turnNumber, long order) = ReserveTurn(_characterId);
            string rootPath = _rootPathOverride ?? _rootPathResolver();
            string directory = Path.Combine(GetRunDirectory(rootPath), _characterId);
            EnsureRunDirectory(directory);
            string contents = MindSessionTranscriptFormatter.Render(cycle, turnNumber, _characterId);
            File.WriteAllText(Path.Combine(directory, CreateTurnFileName(turnNumber)), contents);

            // The cycle's generated images follow the successful turn write as sibling files: each
            // failure is contained separately, so the turn page stays available and later images still write.
            WriteCycleImages(directory, turnNumber, cycle);

            // The index update follows the successful turn write: its failure is contained
            // separately, so the turn page stays available and the previously written index survives.
            try
            {
                UpdateIndex(directory, turnNumber, order, cycle);
            }
            catch (Exception exception)
            {
                TryLogContainedFailure(exception, "Failed to update the mind session transcript index");
            }
        }
        catch (Exception exception)
        {
            // A recording failure never disturbs the running session: it surfaces as a warning only,
            // and even a throwing warning logger stays contained.
            TryLogContainedFailure(exception, "Failed to record the mind session transcript");
        }
    }

    /// <summary>
    /// Appends one settled cycle's entry to the character's process-wide index state and rewrites the character
    /// folder's <c>index.md</c>. State mutation, rendering, and the replacement-safe write all
    /// happen under the state lock, so concurrent updates of one character are serialised and entries are neither
    /// lost nor reordered.
    /// </summary>
    private void UpdateIndex(string characterDirectory, int turnNumber, long order, MindSessionCycleTranscript cycle)
    {
        lock (_stateLock)
        {
            List<MindTranscriptIndexItem> entries = GetIndexEntries();
            int next = entries.FindIndex(item => item.Order > order);
            entries.Insert(next < 0 ? entries.Count : next, new MindTranscriptIndexEntry(turnNumber,
                cycle.Outcome, [.. cycle.ToolInvocations])
            {
                Order = order
            });
            WriteIndex(characterDirectory, entries);
        }
    }

    internal void RecordSceneDecision(string? question, string value, string? payload)
    {
        lock (_decisionQueueLock)
        {
            long order = Interlocked.Increment(ref _indexOrder);
            DateTimeOffset timestamp = DateTimeOffset.Now;
            _decisionWrites = _decisionWrites.ContinueWith(_ => WriteSceneDecision(question, value, payload, order, timestamp),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    internal static Task FlushDecisionWritesForTesting()
    {
        lock (_decisionQueueLock)
        {
            return _decisionWrites;
        }
    }

    private void WriteSceneDecision(string? question, string value, string? payload, long order, DateTimeOffset timestamp)
    {
        try
        {
            lock (_stateLock)
            {
                if (_deactivated || (question is not null && _selectedAnswers.GetValueOrDefault((_characterId, question)) == value))
                {
                    return;
                }

                string directory = Path.Combine(GetRunDirectory(_rootPathOverride ?? _rootPathResolver()), _characterId);
                EnsureRunDirectory(directory);
                List<MindTranscriptIndexItem> entries = GetIndexEntries();
                string message = question is null ? $"**Wake:** {value}" : $"**Decision:** `{question}` → `{value}`";
                int next = entries.FindIndex(item => item.Order > order);
                entries.Insert(next < 0 ? entries.Count : next, new MindTranscriptIndexNote($"{timestamp:HH:mm:ss.fff} — {message}"
                    + (payload is null ? string.Empty : $" ([payload](<{payload}>))"))
                {
                    Order = order
                });
                WriteIndex(directory, entries);
                if (question is not null)
                {
                    _selectedAnswers[(_characterId, question)] = value;
                }
            }
        }
        catch (Exception exception)
        {
            TryLogContainedFailure(exception, "Failed to record a scene decision");
        }
    }

    private List<MindTranscriptIndexItem> GetIndexEntries()
    {
        if (!_indexEntries.TryGetValue(_characterId, out List<MindTranscriptIndexItem>? entries))
        {
            _indexEntries[_characterId] = entries = [];
        }

        return entries;
    }

    private void WriteIndex(string directory, List<MindTranscriptIndexItem> entries)
        => WriteReplacementSafe(Path.Combine(directory, IndexFileName), MindSessionTranscriptFormatter.RenderIndex(_characterId, entries));

    /// <summary>
    /// Writes one file replacement-safely: the content is written to a sibling temporary file first
    /// and moved over the target only once complete, so a failed update cannot destroy the previously written file.
    /// </summary>
    private static void WriteReplacementSafe(string path, string contents)
    {
        string temporaryPath = path + IndexTemporarySuffix;
        try
        {
            File.WriteAllText(temporaryPath, contents);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (Exception)
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception)
            {
                // Cleaning up the abandoned temporary file is best-effort; the containment wrapper reports the
                // original failure.
            }

            throw;
        }
    }

    private void TryLogContainedFailure(Exception exception, string messagePrefix)
    {
        try
        {
            _logger.LogWarning(
                exception,
                $"{messagePrefix} of character '{{CharacterId}}'.",
                _characterId);
        }
        catch (Exception)
        {
            // Logging infrastructure failure must not propagate either.
        }
    }

    /// <summary>Builds the <c>turn-NNNN.md</c> file name, zero-padding to at least four digits.</summary>
    internal static string CreateTurnFileName(int turnNumber)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(turnNumber, 1);
        return $"{TurnFileNamePrefix}{turnNumber.ToString(CultureInfo.InvariantCulture).PadLeft(TurnNumberMinimumDigits, '0')}"
            + TurnFileNameExtension;
    }

    /// <summary>
    /// Enumerates one cycle's generated images with their derived sibling file names: every
    /// invocation that generated an image in invocation order, then every message-carried image of the
    /// cycle's fresh request suffix in request order — the fabricated auto-mode visual-context exchange and its
    /// fallback carriers — numbered per kind within the cycle so the names stay unique within the character
    /// folder. The recorder and the formatter share this single enumeration, so written files and rendered links
    /// cannot diverge.
    /// </summary>
    internal static IReadOnlyList<MindTranscriptImageFile> EnumerateCycleImageFiles(
        int turnNumber,
        MindSessionCycleTranscript cycle)
    {
        ArgumentNullException.ThrowIfNull(cycle);
        ArgumentOutOfRangeException.ThrowIfLessThan(turnNumber, 1);

        List<MindTranscriptImageFile> files = [];
        Dictionary<VisualContextImageKind, int> nextOrdinalPerKind = [];
        foreach (MindTranscriptToolInvocation invocation in cycle.ToolInvocations)
        {
            if (invocation.GeneratedImage is not { } image)
            {
                continue;
            }

            int ordinal = nextOrdinalPerKind.TryGetValue(image.Kind, out int seen) ? seen + 1 : 1;
            nextOrdinalPerKind[image.Kind] = ordinal;
            files.Add(new MindTranscriptImageFile(invocation, RequestMessageIndex: null, image, CreateImageFileName(turnNumber, image, ordinal)));
        }

        foreach (MindTranscriptMessageImage messageImage in cycle.MessageImages)
        {
            int ordinal = nextOrdinalPerKind.TryGetValue(messageImage.Image.Kind, out int seen) ? seen + 1 : 1;
            nextOrdinalPerKind[messageImage.Image.Kind] = ordinal;
            files.Add(
                new MindTranscriptImageFile(
                    Invocation: null,
                    messageImage.RequestMessageIndex,
                    messageImage.Image,
                    CreateImageFileName(turnNumber, messageImage.Image, ordinal)));
        }

        return files;
    }

    /// <summary>
    /// Builds the sibling image file name: derived from the cycle's turn number and the image kind,
    /// with the per-kind ordinal keeping the name unique within the character folder, and the extension fixed by
    /// the kind's media type — minimap PNG, view JPEG.
    /// </summary>
    internal static string CreateImageFileName(int turnNumber, VisualContextImage image, int ordinal)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(turnNumber, 1);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfLessThan(ordinal, 1);

        string extension = image.MediaType switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            _ => throw new ArgumentOutOfRangeException(nameof(image), image.MediaType, null),
        };
        return $"{TurnFileNamePrefix}{turnNumber.ToString(CultureInfo.InvariantCulture).PadLeft(TurnNumberMinimumDigits, '0')}"
            + $"-{VisualContextImage.DescribeKind(image.Kind)}-{ordinal.ToString(CultureInfo.InvariantCulture)}{extension}";
    }

    /// <summary>
    /// Writes each of the cycle's generated images exactly once as a sibling file beside the just-written turn page:
    /// the bytes are the generated image itself as first captured, and each failing write is
    /// contained alone — it warns without disturbing the session and never removes the turn page.
    /// </summary>
    private void WriteCycleImages(string characterDirectory, int turnNumber, MindSessionCycleTranscript cycle)
    {
        foreach (MindTranscriptImageFile file in EnumerateCycleImageFiles(turnNumber, cycle))
        {
            try
            {
                File.WriteAllBytes(Path.Combine(characterDirectory, file.FileName), file.Image.Data.ToArray());
            }
            catch (Exception exception)
            {
                TryLogContainedFailure(exception, "Failed to write a mind session transcript image");
            }
        }
    }

    /// <summary>
    /// Internal test seam: redirects transcript writes away from the real <c>user://</c> tree. Pass
    /// null to restore production resolution, which also deactivates every live recorder so a late continuation
    /// from an abandoned session can never reach the production root. Not public API and not game configuration.
    /// </summary>
    internal static void SetRootPathOverrideForTesting(string? rootPath)
    {
        lock (_stateLock)
        {
            _rootPathOverride = rootPath;
            if (rootPath is null)
            {
                DeactivateAllRecordersLocked();
            }
        }
    }

    /// <summary>
    /// Internal test seam: clears every per-character turn counter and index state so tests
    /// start from a known turn-numbering state, and deactivates every live recorder of a previous scope. Not public
    /// API and not game configuration.
    /// </summary>
    internal static void ResetTurnCountersForTesting()
    {
        lock (_stateLock)
        {
            _nextTurnNumbers.Clear();
            _indexEntries.Clear();
            _selectedAnswers.Clear();
            DeactivateAllRecordersLocked();
        }
    }

    /// <summary>
    /// Deactivates every live recorder: their pending writes become contained no-ops, so recording performed after
    /// test cleanup restored the seams can never touch any root. Must be called while holding
    /// <see cref="_stateLock" />.
    /// </summary>
    private static void DeactivateAllRecordersLocked()
    {
        foreach (MindSessionTranscriptRecorder recorder in _activeRecorders)
        {
            recorder._deactivated = true;
        }

        _activeRecorders.Clear();
    }

    /// <summary>
    /// Latches the sortable process-start run timestamp exactly once per process; the run
    /// directory itself is still created lazily on the first recorded write.
    /// </summary>
    private static string EnsureRunTimestamp()
    {
        lock (_stateLock)
        {
            if (_runTimestamp is null)
            {
                DateTime processStart;
                try
                {
                    processStart = Process.GetCurrentProcess().StartTime;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Process-start time is unavailable on some platforms; the first recorded write's wall-clock
                    // time still yields one stable sortable run directory for this process.
                    processStart = DateTime.Now;
                }

                _runTimestamp = processStart.ToString(RunTimestampFormat, CultureInfo.InvariantCulture);
            }

            return _runTimestamp;
        }
    }

    private static (int TurnNumber, long Order) ReserveTurn(string characterId)
    {
        lock (_stateLock)
        {
            int next = _nextTurnNumbers.TryGetValue(characterId, out int stored) ? stored : 0;
            next = next < 1 ? 1 : next;
            _nextTurnNumbers[characterId] = next + 1;
            return (next, Interlocked.Increment(ref _indexOrder));
        }
    }

    private void EnsureRunDirectory(string directory)
    {
        if (_runDirectoryEnsured)
        {
            return;
        }

        _ = Directory.CreateDirectory(directory);
        _runDirectoryEnsured = true;
    }
}
