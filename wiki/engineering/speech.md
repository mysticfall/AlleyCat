# Speech

## Overview

Speech turns a character's chosen words into audible, lip-synced 3D speech, turns the player's microphone input into
text, and delivers every finished utterance to the characters who hear it. It also tells the AI side when someone is
speaking, so characters can take turns. The player experience it must deliver is on the
[Speech game page](../game/speech.md).

## Design

### Parts

| Part                     | Role                                                                                  |
|--------------------------|---------------------------------------------------------------------------------------|
| Voice (`IVoice`)         | A character's speech origin: identity, position, submission, speaking state, events.  |
| AI voice                 | Queues a character's lines and runs each through generation, lip-sync and playback.   |
| Player voice             | Turns the player's transcripts and recording lifecycle into speech and voice events.  |
| `SpeechGenerator`        | Text to raw WAV audio. Backends: local Supertonic (shipped), OpenAI-compatible HTTP.  |
| `LipSyncPlayer`          | Plays audio through a 3D audio player and drives face blendshapes in time with it.    |
| `Transcriber`            | Captures the microphone and returns text, for button and hands-free input.            |
| Voice activity detection | Finds speech in the microphone stream for hands-free input (Silero, local).           |
| Hearing (`IHearing`)     | A character's ear: receives finished speech and publishes it as a `SpeechPercept`.    |

`SpeechGenerator`, `LipSyncPlayer` and `Transcriber` are abstract extension points: a new backend subclasses one and
is chosen in the character scene. A character's voice node sits on the head, with its generator, lip-sync player and
3D audio player beneath it. Supertonic is unlikely to be updated, so the default engine is expected to change; engines
must stay swappable.

### Character Speech

1. The AI side submits a line to the character's voice. The voice validates it (blank text, disabled voice or missing
   setup fail at once) and admits it to that voice's queue. An ordinary submission returns at admission; a cancellable
   one returns at playback hand-off.
2. The voice works through its queue one item at a time: generate audio, convert it to a playable stream, then prepare
   lip-sync. Generation streams audio whenever the backend supports it (not yet; see
   [Current Gaps](#current-gaps)). Preparing an item may overlap the previous item's playback.
3. Playback hand-off waits until the previous item has finished playing. At hand-off the line becomes audible and is
   committed: the voice then publishes the text to every hearing.
4. Each hearing, including the speaker's own, turns the text, the source voice's ID, any segment identity and any
   declared recipients into an immutable `SpeechPercept`. Interpreting it is the Mind's job: its perception discards
   percepts from its own voice, and the speaker records its own line separately at hand-off.

Lip-sync preparation validates the audio format, resamples a private copy to the backend's rate and runs inference.
Playback applies frames by the audio cursor. Lip-sync never drives the eyes: the eye channels are always removed from
its output, because the gaze and attention system moves the eyes from context (see
[Attention And Gaze](attention-and-gaze.md)).

The shipped lip-sync backend, **Audio2Face**, calls a separate Audio2Face service over HTTP. For regression models it
streams frames: playback starts once a short buffer of frames, scaled to the line's length and capped, has arrived, and
the download continues in the background. The stream's own frame rate, not the requested one, drives timing. If
playback catches up with the download, the face holds its last frame until frames arrive again. Diffusion models use a
batch request.

### Player Speech

The transcriber owns one microphone capture shared by two input paths, chosen by input mode (button only, hands-free
only, or both):

- **Button**: holding the record action records; release or the maximum duration stops it. The recording becomes one
  transcription request.
- **Hands-free**: the stream is converted to mono 16 kHz and fed to voice activity detection, which drives the speech
  lifecycle below. Each closed segment becomes one transcription request, sent at once.

Requests go to an OpenAI-compatible transcription endpoint with the whole recording as a WAV file, a model name, the
content pack's language, and optional prompt and hotword hints. The backend's own configuration chooses the model; the
request name (canonically `whisper-1`) does not. Transcripts of one speech group may finish out of order,
so the transcriber holds each result and releases them in segment order. A blank, failed or cancelled segment moves the
order on without adding text and without discarding its siblings.

The player voice turns transcriber outcomes into speech. It publishes each non-blank transcript through the same
hearing path as character speech, carrying the segment identity for hands-free speech; button speech carries none.
The microphone feeds a muted audio bus, and player speech is never synthesised, so the player hears neither.

### Hands-Free Speech Lifecycle

Hands-free speech has two nested levels:

- A **speech group** is one logical utterance. It opens when voiced audio lasts long enough to qualify as speech, and
  closes when silence reaches the continuation gap.
- A **segment** is one run of voice inside a group. It closes at a shorter endpoint silence. Voice returning before
  the continuation gap starts the next segment of the same group.

A small state machine decides boundaries from detection frames. A little audio before the onset is kept so the first
syllable is not lost; nothing before a qualified onset is ever published. Reaching the maximum speech duration
force-closes the group, keeps what was captured, and waits for clean silence before listening again.

Each group has an opaque ID, and each segment a zero-based index within it, with a flag that marks segments after the
first. This identity travels with outcomes, percepts and lifecycle events, so the AI side can join one group's segments
into one utterance. It is identity only.

A button press during an open group abandons the group, including requests in flight, publishes nothing for it, and
blocks hands-free admission until the button session ends. Opening the game menu likewise abandons an open group, and
hands-free listening stays stopped until the menu closes (intended; see
[Game Shell: Current Gaps](game-shell.md#current-gaps)).

### Speaking State and Lifecycle Events

Every voice has a speaking window: a speaking state, with events when it opens and closes. The AI side uses it for
turn-taking. The base voice owns the state and events; each kind of voice only decides when its window opens and closes:

- **AI voice**: opens at first admission and stays open across queued lines. Closes when the last line finishes
  playing, on failure or cancellation that leaves nothing playing, on a queue flush, or on teardown.
- **Player voice**: opens when recording starts (button press or qualified hands-free onset) and stays open across
  pauses. Closes only when no button recording, open group or unsettled segment remains, or on teardown.

When the window closes in the same step as a publication, it closes before listeners receive the speech, so a Mind
reading the speech sees the speaker as already finished.

The player voice also raises textless lifecycle events, which go straight to Minds and never to hearing:

- **Started**: at a qualified hands-free onset, carrying the real group identity, raised before the window opens. A
  button press raises it with a private token instead.
- **Resumed**: when speech resumes within a group.
- **Settled**: exactly once per segment and per button press, as published, blank, failed or abandoned. A button press
  that yields no speech settles its token; one that yields speech settles through its ordinary publication.

When a button press pre-empts a group, the group's segments all settle before the button's start event.

### Failure Outcomes

The lip-sync outcomes below are the intended design; [Current Gaps](#current-gaps) lists where the code differs.

- **Generation or conversion fails:** the line is not played or published, the voice emits its failure signal, and
  the queue moves on.
- **Lip-sync preparation fails:** the line plays and is published without lip-sync. This includes a backend that is
  unreachable or rejects the audio. Losing lip-sync is a serious failure, but a still face is better than a silenced
  line.
- **Predecessor's lip-sync download runs long:** the next line waits, within a bounded settlement window, and then
  plays late with its lip-sync. Past the window it fails like a generation failure; it never plays without lip-sync.
- **Streaming lip-sync fails during playback:** the audio plays on to the end without further face animation, and the
  line completes normally, so the speaking window closes. The line was already published at hand-off.
- **Transcription fails:** the transcriber emits its failure signal; the player voice settles the segment or button
  press as failed and publishes nothing.
- **Voice detection cannot start or stops working:** hands-free input is disabled and the player gets one notice,
  "Automatic voice detection is unavailable. Use push-to-talk.", without the second sentence when the button path is
  off. It is a single Warning whose entry shows as a notice (see
  [Logging And Notices](runtime-foundations/logging-and-notices.md)); the full log keeps the input mode, model path
  and failure detail.

### Cancellation and Commitment

Playback hand-off is the point of no return. Before it, an AI voice line can be withdrawn; after it, the line plays to
the end and counts as said (see [Current Gaps](#current-gaps)).

- Cancelling before admission admits nothing.
- A cancellable submission cancelled before hand-off is dropped silently, with the rest of that voice's queue. The line
  already playing finishes. Cancellation after hand-off does nothing.
- An explicit cut stops the voice at once and silently drops its whole queue; later lines start a fresh queue. The
  cut exists for future character interjection, which is not implemented yet.
- Removing the voice from the scene settles everything without callbacks on freed nodes.
- Silent means no failure signal, no publication and no retry.

A line stopped after hand-off was already committed, so listeners and memory treat it as fully said. This is a known
gap; see [Current Gaps](#current-gaps).

The AI voice also offers an optional admission capability for the AI's speak action. Admitting a line and recording it
as protected in the agent runtime happen as one step, arbitrated against the player's start and resume events. If the
event wins, the line is refused before any audio is made and the speak action reports it as not delivered. If admission
wins, the line is protected: that turn of the player's speech cannot cancel it. A voice without the capability uses the
ordinary cancellable path and is never refused.

### Interfaces

Other systems, mainly the AI area's [Mind](character-minds/memory-and-session.md#observations-and-memory) and
[Agent Runtime](character-minds/memory-and-session.md#agent-session), depend on these:

- **Voice (`IVoice`)**: line submission (ordinary or cancellable), the explicit cut, the speaking window and its
  events, and the player voice's start, resume and settlement events.
- **Hearing (`IHearing`) and `SpeechPercept`**: each committed utterance as an immutable percept with text, source
  voice ID, any segment identity and any declared recipients.
- **Protected admission**: the optional voice capability that admits a line and records it as protected in one step.

Speech guarantees the Mind these signals: a speaking window that stays open for a whole speech group; each segment
delivered as soon as it settles, in order, with its group identity, possibly as an unfinished sentence; and start,
resume and settlement events per segment. The AI area owns what a Mind does with them: waiting while an attended
speaker talks, dropping work made stale by a resume, joining a group's segments into one utterance, and deciding when
to reply.

### Current Gaps

This page describes the intended design. The code does not yet follow it here:

- **Streaming generation.** Generators can deliver audio in chunks, but the voice does not use them yet; each line
  waits for its whole clip.
- **Lip-sync preparation failure.** The line is currently silenced: not played or published, with the failure signal
  emitted.
- **Streaming lip-sync failure mid-line.** The audio currently stops at that point instead of playing on to the end.
- **Cut lines count as said.** A streaming lip-sync fault already cuts a published line partway, and listeners and
  memory still treat it as fully said. Future interjection through the explicit cut would do the same. This is
  unsolved and should be fixed.

## Key Decisions

- **Commit at playback hand-off.** A line counts as said, and is published and remembered, only once it starts to be
  heard. Committing at admission would let characters remember words nobody heard. Waiting for playback to finish would
  let late cancellation retract audible speech.
- **Protect at admission, separately from commitment.** Arbitration against the player's onset needs a decision before
  any audio exists. Queue admission is the earliest point that is both atomic and meaningful, so it decides the race.
  A fixed lock order (see Constraints) lets the two paths race without deadlock. Speech defines the capability and
  the runner supplies the transaction, so Speech does not depend on Mind. The capability is found as an optional
  interface, never by casting to the concrete voice.
- **Queue per voice; never replace.** A queued line waits for its predecessor to finish playing. Letting the newer line
  replace the playing one, which is how direct lip-sync playback behaves, would cut characters off mid-sentence. Queues,
  generators and flushes are per voice, so characters never block each other.
- **Prepare in the background, gate the hand-off.** Generation and lip-sync for the next line run while the current
  line plays, which hides most of the latency. A successor's streaming inference waits for the predecessor's download
  to end on its own, and never cancels it. The successor then plays late, together with its lip-sync. The wait is
  bounded: past a short settlement window the successor fails rather than stalling the queue.
- **Stream generation wherever possible.** Cutting the delay between the player's speech and a character's reply is a
  priority, so generation streams whenever the backend supports it. Only a backend that cannot stream returns whole
  clips. Not yet implemented; see [Current Gaps](#current-gaps).
- **Prefer a still face to silence.** When lip-sync fails, the line still plays. Dropping audible speech to keep the
  face consistent would lose the words themselves. Not yet implemented; see [Current Gaps](#current-gaps).
- **Eyes belong to gaze, not lip-sync.** Lip-sync backends can output eye rotation, but it knows nothing of what the
  character is looking at. The context-aware gaze and attention system drives the eyes instead.
- **Generators return raw audio; lip-sync adapts its own copy.** Playback keeps the generator's quality and sample
  rate, and generators need not know any lip-sync backend's requirements.
- **Stream lip-sync frames with a conservative start buffer.** Waiting for full inference delays audible speech in
  proportion to line length. A small buffer plus holding the last frame when the download falls behind keeps audio
  smooth without stalling.
- **Local timing on the sample timeline.** Every hands-free boundary is decided from sample positions in the resampled
  stream, never from frame deltas, wall-clock time or network arrival. This keeps segmentation deterministic, testable
  and independent of request latency. Audio is cut at the exact deadline even though detection works in whole frames.
- **Segments, not streaming transcription.** One whole-segment request per pause gives an authoritative transcript
  soon after each pause with no draft text to reconcile. Streaming transcription was rejected: its helper endpoint drops
  hotwords and it would need speculative drafts.
- **A custom multipart request.** The SDK's request options cannot express the hotwords extension, so the transcriber
  builds the form itself.
- **Incremental capture.** Fetching a whole recording at once on release took time proportional to its length and froze
  the game. Draining a capture ring buffer a bounded batch at a time keeps release short, and storing mono halves the
  memory.
- **Manual input wins.** The button path bypasses detection entirely, so it stays predictable, and pre-empting the
  open group prevents two overlapping turns or two transcripts of the same speech.
- **Hearing only acquires.** Hearing knows nothing about its owner or the Mind; attribution and attention belong to
  perception. Lifecycle events are not speech and never become percepts.
- **Detection failure ends the turn.** If voice detection cannot run, the button path keeps working. The failure is
  reported as a transcription failure in hands-free-only mode, and in any mode when a hands-free group was open, so
  the player's speaking window closes instead of waiting for speech that will never come.
- **Optional startup probing.** Lip-sync does not check the Audio2Face service at startup unless asked, so a
  development session without the service starts quietly.
- **Detect CUDA by trying it.** The local generator tries to start a CUDA session and falls back to CPU on any
  failure. The GPU runtime package lists CUDA even when its native libraries cannot load, so checking
  the provider list would give the wrong answer.
- **A committed, pinned detection model.** The Silero model ships in the repository at a fixed path, so there is no
  install step and behaviour is the same on every machine. The model path is fixed; of the model's settings, only
  the speech-probability threshold is tunable.

## Constraints

- **Threading.** Godot API calls, state changes, signals and voice events happen on the Godot thread. Generation,
  inference and transcription run on workers, which receive only managed, immutable data and never read Godot
  resources. Results return through a deferred dispatcher that checks the node is still alive; after teardown, no
  late work may change state or emit events.
- **Real-time.** Frames keep advancing during all backend work, including any synchronous setup a backend does before
  returning its task. Releasing the record button must not do work proportional to the recording's length.
- **One at a time per voice.** A voice has at most one generation and one lip-sync inference in flight. Distinct voices
  run concurrently.
- **Lock order.** Admission takes the voice's submission lock before the agent runtime's state lock; the onset path
  takes only the runtime's lock and never the voice's.
- **Audio format.** Speech audio is 16-bit PCM mono WAV at any sample rate. Stereo and other formats are rejected.
- **Identity.** A voice's ID is its character's ID, assigned when the character is installed, so its full ID is
  `voice:<character-id>`. Compare identities by ID, never by object reference. The ID and the speaker recognition key
  support attribution; they do not prove who is speaking.
- **Hearing reach.** Every hearing in the scene receives every publication. Declared recipients are information for
  listeners, never a filter.
- **Language.** The content pack's language is resolved once on the Godot thread and fixed for each transcriber and
  generator's lifetime. It overrides configured defaults. The backend's transcription model must be multilingual.
- **Diagnostics never change behaviour.** Latency entries go through the shared pipeline log. The only transcription
  entry that can show a notification fires once per request, before dispatch, with only the source, duration and byte
  count. Streaming lip-sync diagnostics carry an opaque request ID. Neither may include speech text, audio, hints,
  credentials, endpoints or player data.
- **Model files.** Local ONNX models (Supertonic, Silero) must exist as real files reachable by absolute path,
  including in exported builds. Supertonic sessions are shared across characters, each character keeping its own
  settings; a failed shared load is reported to every user without retrying.
- **Configuration surfaces.**
  - `STT` section: host, optional API key, model, language, optional prompt and hotwords, timeout.
  - `TTS` section: settings for the OpenAI-compatible generator.
  - Supertonic generator exports: model and voice-style folders, voice and override, language, speed, quality steps,
    execution backend.
  - Transcriber exports: input mode, record action, hands-free tuning, maximum recording length, and a debug
    transcript notification (off by default). A bare transcriber defaults to button only; the shipped player
    template enables both.
  - Audio2Face exports: service address, startup probing, streaming buffer, timeouts, frame rate.

## External Dependencies

- **WhisperLive**: speech-to-text server, run in Docker, with an OpenAI-compatible transcription endpoint that accepts
  hotwords. It ships with a multilingual model; the first start downloads it into a persistent cache.
- **Audio2Face API server**: a separate service with its own repository, also run in Docker. It serves batch blendshapes
  and an NDJSON stream (metadata, then numbered frames, then a completion record). The service owns its side of that
  contract; AlleyCat owns the client.
- **Supertonic**: local speech-synthesis ONNX models with preset voice styles. The OpenRAIL-M licence must ship with
  the models; the pipeline follows the MIT-licensed reference implementation.
- **Silero VAD**: local voice activity detection model (MIT), committed to the repository.
- **ONNX Runtime**: GPU package with CUDA and CPU providers, for all local models.
- **OpenAI .NET SDK and an OpenAI-compatible TTS server**: optional; only for the HTTP speech generator.

## Verification

### Character Speech

- Busy submissions are queued, not rejected. They play in order, each in full, with no overlapping generation or
  inference within one voice. Preparation overlaps the previous line's playback, and hand-off waits for it to finish.
- Ordinary submission returns at admission, cancellable submission at hand-off. Blank, disabled and unconfigured
  submissions fail before admission.
- A generation or conversion failure is signalled and the line is not published. A lip-sync preparation failure plays
  and publishes the line without lip-sync (intended; see [Current Gaps](#current-gaps)). A line whose predecessor's
  download outlasts the settlement window fails; within the window it plays late with its lip-sync. No failure blocks
  the next line or leaks into its preparation.
- Cancellation before hand-off is silent and flushes the queue without cutting the playing line. Cancellation after
  hand-off changes nothing. A cut stops playback and silently drops the whole queue. Cuts and flushes affect only their
  own voice.
- Admission arbitration: when the player's onset wins, there is no audio, queue item, publication or self-observation,
  and the speak action reports not delivered. When admission wins, the line survives the onset and settles naturally.
  Voices without the capability are never refused.
- Teardown with work active or queued causes no access to freed nodes, no late publication and no false failure.

### Lip-Sync and Generation

- The voice accepts 16-bit mono WAV at any rate and rejects other formats. Lip-sync resamples only its inference copy
  and playback keeps the source rate. The eye channels never reach the face.
- Streaming: playback starts after the scaled buffer, before the download ends. The stream's frame rate drives timing.
  Starvation holds the last frame and recovers. A truncated stream plays the audio to the end and completes (intended;
  see [Current Gaps](#current-gaps)). Stopping cancels the download. Request and idle timeouts fail clearly.
  Diffusion models use the batch path. The NDJSON reader enforces record order and counts.
- Startup without the Audio2Face service neither blocks nor logs a connection error unless probing is enabled.
- Generation runs one request at a time per generator, generators run concurrently, and a failed request settles only
  itself. A backend that supports streaming is used in streaming mode (not yet; see [Current Gaps](#current-gaps)).
- The local generator writes native-rate PCM WAV without resampling, falls back to the default voice style for unknown
  names, uses CPU when asked or when CUDA fails, and shares sessions between characters.

### Player Speech

- Release and final drain stay bounded however large the capture backlog. Frames advance while transcription is
  pending. Capture-to-mono conversion is exact, including clamping, NaN and infinity.
- Empty captures fail without a request. Repeated sessions carry no stale audio. Teardown at any stage suppresses late
  callbacks.
- The WAV upload does not copy the recording, and retries resend an identical file.
- Requests carry the configured fields and the content pack's language: English and Korean packs, and English as the
  fallback.
- Hands-free timing follows the sample timeline: onset qualification, endpoint, continuation, force-close and rearm,
  including a silent frame that crosses both deadlines and a voiced frame exactly at the continuation deadline.
- Exactly one request per segment. Out-of-order results are released in segment order; failures and blanks do not
  discard siblings.
- A button press abandons the open group and blocks hands-free admission until the button session ends.
- Detection failure leaves the button path working and produces one transcription failure in hands-free-only mode or
  whenever a hands-free group was open.

### Speaking State and Hearing

- Each voice kind opens and closes its window at its boundaries. The window closes before a same-step publication.
- The player window stays open across pauses and a button pre-emption, and closes only when everything has settled.
- Start, resume and settlement events carry the right identity, fire exactly once, carry no text and never reach
  hearing. Pre-emption settles the group's segments before the button's start event.
- Hearing turns each non-blank publication into one immutable percept with source ID, segment identity and declared
  recipients. It ignores blank text and depends on nothing in Mind.
