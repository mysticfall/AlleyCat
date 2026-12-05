# Example Locomotion Take

This folder holds the Kimodo prompts and constraints that generated the `default_male` locomotion take
(`game/assets/animations/locomotion/default_male/source/locomotion_default_male.blend`). Treat it as a worked
example of how to lay out a take, not as a recipe to run unchanged: frame indices, root speeds, and foot pins all
follow from the durations below, so changing any segment means rebuilding the constraints.

- `prompts.txt`: line 1 is the prompt list, one sentence per segment; line 2 holds each segment's duration in
  seconds.
- `constraints.json`: the Kimodo constraint list for the whole take, at 30 fps.

## Take Layout

Each travelling segment runs longer than one gait cycle, so a clean cycle can be cut from its middle, where the
transition from the previous segment has worn off. The standing turn repeats in alternating directions, so the middle
turns start and end from a neutral stance instead of whatever pose the previous segment left behind.

| Segment | Frames (0-based) | Prompt |
| --- | --- | --- |
| Forward | 0–239 | A man walks naturally. |
| Backward | 240–479 | A man walks backwards. |
| Left sidestep | 480–719 | A man sidesteps left without crossing feet. |
| Right sidestep | 720–959 | A man sidesteps right without crossing feet. |
| Left crossover | 960–1199 | A man crosses the right foot in front while stepping left. |
| Right crossover | 1200–1439 | A man crosses the left foot in front while stepping right. |
| Turns L, R, L, R, L, R | 1440–2159, 120 frames each | A man takes steps to turn left/right in place. |

## Constraints

Only the root path and, for the sidesteps, the feet are constrained. Earlier takes that also pinned a full-body pose
at segment boundaries inherited that pose's backward lean and forward-held hands, so avoid full-body constraints
unless the pose itself is what you want.

- **Root path with heading** (`root2d`, every 15 frames and on each segment's last frame): forward and backward
  travel 0.596 m/s along ±Z, the sidesteps 0.3 m/s along ±X, and the crossovers 0.447 m/s along ±X, all facing +Z.
  Each turn pins its heading only on its first and last frames, ±90° apart.
- **Root path without heading** (`root2d`, inside the turns): keeps the character in place while it turns freely.
- **Foot pins** (`left-foot`, `right-foot`, sidesteps only): planted feet alternate every 15 frames. Without them,
  Kimodo strafes with crossing legs whatever the prompt says. Each pin's root height is raised so the pinned foot
  and toe sit 1.5 cm above the floor; pins below the floor push the feet through it.

## Generating

Run from a scratch directory under `game/temp/`, with the prompts and durations from `prompts.txt`:

```sh
HF_HUB_OFFLINE=1 TRANSFORMERS_OFFLINE=1 TMPDIR="$PWD" kimodo_gen "$PROMPTS" --model Kimodo-SOMA-RP-v1 \
  --duration "$DURATIONS" --seed 2024 --num_samples 6 --diffusion_steps 100 --num_transition_frames 5 \
  --constraints constraints.json --bvh --bvh_standard_tpose --output "$PWD/take"
```

Kimodo follows prompts loosely: it picks up keywords, and detailed body-part descriptions tend to backfire, so keep
prompts short and plain. Generate several samples and screen them by measurement rather than by eye alone: torso lean,
arm swing and hand spread, stance width, lowest foot height, whether the feet cross during sidesteps, root travel, and
how closely a left turn mirrors a right turn. The shipped take is sample 0 of seed 2024.

Import the chosen BVH into the matching character's `kimodo_retarget_setup.blend` through the Kimodo Bridge, with
`Kimodo_Source` as the reused armature, then pick each role's range from the middle of its segment as described in
[Multi-Take Reviewed Sets](../../README.md#multi-take-reviewed-sets).
