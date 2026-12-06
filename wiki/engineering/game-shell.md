# Game Shell

## Overview

The game shell runs the startup flow from splash to the first scene, hosts the head-up widget layer that any system
can post debug text and notices to, and provides the controller-driven game menu that pauses the world or quits.
It also owns the single exit path the rest of the game uses. The player experience it must deliver is on the
[Game Shell game page](../game/game-shell.md).

## Design

### Parts

| Part           | Role                                                                                            |
|----------------|-------------------------------------------------------------------------------------------------|
| Game root      | The global singleton: runs the startup flow, mirrors the pause state and owns the exit request. |
| Splash screen  | Fades the logo in, holds it and fades it out, then signals that it has finished.                |
| Loading screen | Loads a scene in the background with progress, then waits for a recentre before switching.     |
| `UIOverlay`    | Hosts head-up widgets and resolves them by capability.                                          |
| Debug widget   | Shows one debug message at the bottom centre; hidden when empty.                                |
| Notice widget  | Shows a newest-first stack of expiring notices in the top-left.                                 |
| Game menu      | A hidden overlay widget that pauses the world while open and offers Resume and Exit Game.       |

All shell UI is 2D and lives in the global scene's UI viewport, which the XR runtime shows to the player as a
head-following panel (see [Global Scene](runtime-foundations/index.md#global-scene) and
[Hand Tracking](hand-tracking.md#xr-runtime-boundary)). The loading screen and the overlay are permanent children of
that viewport; the splash is created only for startup.

### Startup Flow

1. When the game root is ready, it creates the splash in the UI viewport unless the `--skip-splash` user argument is
   present. Only arguments after Godot's `--` separator count, the same way as the game's other custom switches.
2. It waits for the splash to finish, then for XR initialisation. If XR fails to initialise, it requests exit with a
   failure code.
3. It shows the loading screen and frees the splash.
4. It resolves the start scene through content-pack resolution (see
   [Content Packs](content-packs.md#selection)), falling back to the configured
   fallback scene, and asks the loading screen to load it. If loading cannot start, it requests exit with a failure
   code.
5. The loading screen polls the engine's threaded loader every frame and shows its progress. Loading counts as done
   when the loader reports it loaded or progress reaches full. A failed load is not yet handled (see
   [Current Gaps](#current-gaps)).
6. On completion it hides the progress bar, replaces the message with the recentre instruction and waits for the XR
   manager's pose-recentred event. Only then does it switch to the loaded scene and announce completion; the game root
   hides it in response.

### Widget Overlay

The overlay finds a widget by depth-first search of its own subtree and returns the first node implementing the
requested capability. Widgets are marked by an empty marker interface, `IUIWidget`, and expose their capability
through further interfaces: `IDebugWidget` (set or clear one message) and `INotificationWidget` (post a notice with a
lifetime, clear all, and a maximum queue size). Resolution comes in two forms: optional, returning nothing when absent,
and required, failing loudly when absent.

Debug and notice calls are fail-soft. Through the overlay or through helpers callable from any node (which locate the
overlay at its fixed global path), a missing overlay or widget produces a warning and a false result, never an
exception. A blank debug message clears the widget; a blank notice posts nothing.

The notice widget inserts each new notice at the top, schedules its removal after its lifetime, and drops the oldest
when the queue exceeds its maximum. A non-positive lifetime removes the notice at once. Expiry timers run during a
pause.

### Game Menu

The menu is an overlay widget, hidden by default and discoverable like any other. It processes even while the tree is
paused and ignores pointer input. It listens to raw action events from both XR hand controllers:

- **Toggle**: the menu action from the configured menu hand only (left by default) opens or closes it.
- **Navigate**: either hand's thumbstick moves the selection one step when its vertical component crosses the dead
  zone while navigation is armed. Navigation re-arms only when the stick's magnitude falls back below the dead zone.
  Opening the menu with either stick deflected starts disarmed. Up (positive Y, as OpenXR reports it) moves to the
  previous option, and the selection wraps.
- **Confirm**: either hand's trigger confirms. Resume closes the menu. Exit Game requests exit with a success code and
  leaves the menu open and the world paused.

Opening resets the selection to Resume and pauses the scene tree through the game root. Closing hides the menu and
defers the unpause to the end of the frame. Leaving the tree while open unpauses at once. The menu binds to the
controllers when XR initialisation completes, or immediately if it has already completed.

### Pausing Gameplay

The pause is the engine's scene-tree pause; there is no separate input-gating service. Pausable nodes stop processing
on their own. The XR runtime subtree always processes, so tracking continues and controller events keep arriving
during the pause. Every gameplay node that handles controller events must therefore check whether it can process and
ignore events while it cannot. Each gameplay system that reads controller input owns clearing or reconciling its own
held input at the pause and resume boundaries; the shell does not do it for them. For example:

- Player control clears locomotion input. Grabs held at the pause are kept: it records the physical grip state
  during the pause, then reconciles each hand once on resume, releasing a grab whose grip is known to be open and
  never replaying a press made while paused (see
  [Game-Menu Pause](touch-and-grabbing/grab-input.md#game-menu-pause) and
  [Player Movement](player-movement.md#interfaces)).
- The optical grab coordinator resets its accumulated grab edges at the pause, keeping a recognised grab, so no burst
  of edges fires on resume.
- The transcriber stops an active button recording through its normal stop path; transcription completes after the
  unpause (see [Player Speech](speech.md#player-speech)). Only a fresh trigger press starts a new recording.
- The transcriber stops hands-free listening for the length of the pause, so no speech from the pause reaches the
  characters. A speech group open when the pause begins is abandoned, as a button press abandons one (see
  [Hands-Free Speech Lifecycle](speech.md#hands-free-speech-lifecycle)): requests in flight are dropped, nothing
  more of it is published, and segments already published stay published. Not yet implemented; see
  [Current Gaps](#current-gaps).

### Exit

Every quit goes through the game root's exit request: Exit Game, closing the window, and the startup failures above.
The request is idempotent. It logs the exit code, stops shared model workers and drains diagnostics, then quits the
tree with that code.

### Interfaces

- **Widget host (`UIOverlay`, `IUIWidget`)**: the extension point for head-up widgets. A new widget is a node under the
  overlay implementing the marker and its own capability interface; callers resolve it by capability.
- **Debug and notice capabilities (`IDebugWidget`, `INotificationWidget`)** and the fail-soft helpers callable from any
  node. Logging's notification sink posts through the notice capability (see
  [Logging And Notices](runtime-foundations/logging-and-notices.md)), and speech posts
  service failures.
- **Pause state**: the game root's paused flag mirrors the scene-tree pause. Gameplay nodes that consume controller
  events must follow [Pausing Gameplay](#pausing-gameplay).
- **Exit request**: the single way to quit with an exit code, overridable so tests can intercept it.

### Current Gaps

- **A start scene that exists but fails to load stalls startup.** When the engine's threaded loader reports failure,
  or the loaded resource is not a scene, the loading screen logs an error and stops loading but stays on its loading
  message. It neither requests exit nor falls back to another scene.
- **Hands-free listening continues across the pause.** The transcriber's pause handling stops only a button recording.
  Its processing pauses with the tree, but the microphone keeps feeding the capture buffer, so up to a buffer's worth
  of audio from the pause is fed to voice detection after resume.
- **An open speech group survives the pause.** A group open when the pause begins is neither closed nor abandoned.
  Because the detection timeline does not advance while paused, the group carries on after resume: its pending
  segments still complete and publish, and speech after resume joins the same group.

## Key Decisions

- **Pause with the engine, not a gate.** Pausing the scene tree stops every pausable system with no per-system wiring.
  The price is that always-processing XR controller events reach gameplay nodes during the pause, so each consumer
  guards itself.
- **Defer the unpause on close.** The input edge that closes the menu, such as the trigger pull confirming Resume,
  also reaches gameplay consumers subscribed after the menu. Unpausing at once would let that same pull start a voice
  recording. A close and reopen within one frame would be undone by the deferred unpause; real XR
  button edges cannot produce that.
- **Unpause on teardown.** A freed menu must never leave the tree stuck paused.
- **Drive the menu from raw XR actions.** XR controllers do not produce Godot's UI focus actions, and pointer input is
  out of scope, so the menu reads action events directly and latches navigation to one step per gesture.
- **Stop a recording at the pause boundary.** Discarding it would lose the player's words; leaving it running would
  record into a frozen world. The normal stop path keeps one transcription per recording.
- **Exit without closing the menu.** The world stays paused while shutdown drains workers.
- **Bind late to XR.** The overlay enters the tree before the XR runtime is chosen, so the menu handles both orders.
- **Gate the first scene on a recentre.** The scene starts only once the player stands in a known, recentred pose,
  rather than wherever the headset happened to be during loading.
- **Create the splash only when needed.** Keeping it out of the global scene lets the skip flag avoid it entirely
  and frees it once startup moves on.
- **Resolve widgets by capability.** Callers depend on what a widget can do, not on its node path or class, so
  widgets can be rearranged or replaced in the scene alone.
- **Fail soft for diagnostics.** Debug text and notices must never break gameplay, including in scenes and tests that
  run without the global overlay.

## Constraints

- **Threading.** Widgets are touched only on the Godot thread. Posts from background work, such as logging, must be
  marshalled there first.
- **Process modes.** The menu, the loading screen and the XR runtime subtree process while paused. Gameplay nodes stay
  pausable.
- **One exit path.** Code that needs to quit calls the exit request, never the engine's quit directly.
- **Layout.** Notices occupy the top-left and grow downward; debug text sits at the bottom centre; the bottom region
  stays free of notices.
- **Configuration surfaces.**
  - Game root: fallback start scene, splash scene.
  - Command line: `--skip-splash` after `--` (usage: [Launch Options](../../README.md#-launch-options)).
  - Splash: fade-in delay, fade duration, hold between fades.
  - Loading screen: loading message and recentre instruction text.
  - Notice widget: maximum queue size (default ten, minimum one); per-notice lifetime (default three seconds).
  - Game menu: menu hand, toggle, navigate and confirm action names, navigation dead zone.

## External Dependencies

- **Godot threaded resource loading**: background scene loading with progress.
- **XR runtime** (OpenXR, or the mock runtime): controller action events, the pose-recentred event and the
  composited UI panel, through the [Hand Tracking](hand-tracking.md#xr-runtime-boundary).

## Verification

### Startup and Loading

- The splash fades in after its delay, holds, fades out and then signals completion; the logo is centred at about
  half the viewport width.
- With `--skip-splash` after `--`, no splash is created and startup continues to loading; before `--` it has no
  effect.
- Loading starts a background load of the requested scene and reflects its progress. On completion the progress bar
  hides and the recentre instruction shows; the scene changes and completion is announced only after the
  pose-recentred event.

### Widget Overlay

- Optional resolution returns the first matching widget in the subtree or nothing; required resolution fails when
  none exists.
- Debug set and clear reach the debug widget; a missing widget or overlay warns and returns false without throwing.
- Notices are inserted newest first, expire after their lifetime, respect the maximum queue size by dropping the
  oldest, and clear on request; a missing widget or overlay warns and returns false.
- Notices sit top-left and debug text bottom centre in the overlay layout.

### Game Menu and Pause

- The packed overlay contains the menu, hidden, always processing, discoverable by capability, with the title and
  both options, Resume selected.
- The menu hand's menu button opens the menu and pauses the tree; the other hand's is ignored. Toggling and Resume
  both close the menu and unpause at the end of the closing frame.
- Navigation steps once per gesture from either hand, needs a return to neutral, starts disarmed when a stick is
  already deflected, and wraps in both directions.
- Exit Game from either hand requests exit with a success code while the menu stays open and the tree paused.
- While paused, locomotion, grab and recording inputs have no effect, and act again after the unpause.
- A grab held at the pause survives it; on resume a grip opened during the pause releases once, and a press and
  release made during the pause creates no grab.
- No hands-free speech from the pause is transcribed or published (intended; see [Current Gaps](#current-gaps)).
- A speech group open when the pause begins is abandoned: its in-flight requests publish nothing, no later speech
  joins it, and segments published before the pause are unaffected (intended; see [Current Gaps](#current-gaps)).
- A stick held through the pause is cleared and does not move the player until a fresh axis event; a trigger held
  through the unpause does not start a recording; the trigger that confirms Resume does not start one either.
- A recording active when the menu opens stops at the pause and yields exactly one transcription request after the
  unpause.
- A menu added after XR initialisation binds through the already-initialised path. Freeing an open menu unpauses the
  tree and stops it consuming input.
