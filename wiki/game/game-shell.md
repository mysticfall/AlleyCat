# Game Shell

## Purpose

The game shell is everything around play: starting the game, loading a scene, the head-up layer for notices, and the
menu that pauses or quits. It serves [Immersion](vision.md#goals) by keeping all of it inside the headset, operated
with the VR controllers, so the player never needs a monitor, keyboard or mouse. Loading starts the content pack's
own scene, so each author's game opens where they chose ([A Platform For Authors](vision.md#a-platform-for-authors)).

## Player Experience

### Starting the Game

- The game opens with the project logo, centred at about half the view's width, which fades in, holds and fades out.
  The sequence needs no input.
- Developers can start the game with a command-line option that skips the logo and goes straight on to loading.
- While the start scene loads, a centred loading message sits above a progress bar that fills as loading advances.
- When loading finishes, the progress bar disappears and the message asks the player to stand up straight and
  recentre their headset. The scene starts only after the player recentres, so the player begins in a known pose.
- The scene started is the selected content pack's start scene, or the built-in fallback scene when no pack resolves.

### Head-Up Layer

- Interface elements appear on a panel in front of the player that follows their head.
- Short text notices from the game, such as a speech service failing, appear in the top-left of the view. The newest
  notice is on top, each disappears by itself after a few seconds (three by default), and only the most recent ten
  are kept.
- The bottom of the view is kept free of notices.

### Game Menu

- Pressing the menu button on the left controller opens the menu; pressing it again closes it. The right
  controller's menu button does nothing.
- The menu is a centred panel titled "Menu" with two options, "Resume" and "Exit Game". The selected option is
  highlighted, and "Resume" is selected each time the menu opens.
- Pushing either thumbstick up or down moves the selection one step. The stick must return to centre before the next
  step, and the selection wraps around at both ends. A stick already pushed when the menu opens must return to centre
  before it moves the selection.
- Pulling either trigger confirms the selected option. "Resume" closes the menu. "Exit Game" quits the game without a
  confirmation prompt.
- While the menu is open, the world is paused and stands still. The player's head and hand tracking keep working.
- While the menu is open, the player cannot move, turn, grab or start recording speech.
- An object held when the menu opens stays held through the pause. On resume, a hand the player opened during the
  pause lets go once, and a grip pressed and released during the pause grabs nothing (see
  [Grab Buttons And Real Hands](touch-and-grabbing.md#grab-buttons-and-real-hands)).
- Hands-free listening stops while the menu is open: nothing the player says during the pause reaches the characters
  (see [Current Gaps](#current-gaps)).
- Hands-free speech the player is partway through when the menu opens is thrown away, not finished or transcribed.
  Parts of it that characters already heard before the menu opened stay heard (see [Current Gaps](#current-gaps)).
- A speech recording in progress when the menu opens stops there and is transcribed normally once the game resumes;
  it is neither lost nor kept running.
- Nothing carries over from the menu into play: the trigger pull that confirms "Resume" does not start a recording, a
  trigger held through the resume does not start one until it is pulled again, and a thumbstick held through the
  pause does not move the player until it moves again.
- Closing the game window also quits the game.

## Limits

- The menu has no other options (such as settings), no sounds, haptics or animation, and cannot be pointed at or
  clicked.
- Quitting does not save the game.
- The menu pauses the whole world; nothing can keep running selectively while it is open.
- Notices keep counting down while the menu is open.

### Current Gaps

- If the start scene is present but cannot be loaded, the game stays on the loading screen.
- Hands-free listening is not stopped while the menu is open. A fraction of a second of speech from the pause can
  still be picked up after resuming.
- Hands-free speech the player was in the middle of when the menu opened is not thrown away. It carries on after
  resuming as the same utterance, and what the player says next is joined to it.

## Design

See the [Game Shell engineering page](../engineering/game-shell.md).
