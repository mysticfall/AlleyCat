# Touch And Grabbing: Contact And Physics

This page belongs to [Touch And Grabbing](index.md). It covers physical contact that isn't a grab: the physical
interaction API, receiver-end contact sensing and classification, the direction for physical response, and the
physics chain.

## Physical Interaction

A small API separates who initiates a physical interaction from who interprets it.

- **Sources.** `IPhysicalInteractionSource` is a tagged marker for anything that can initiate an interaction.
  `IImpactPhysicalInteractionSource` adds the source's own impact state, its velocity. Sources never poll receivers,
  filter them by tag or carry event-specific contact data.
- **Interactions.** `IPhysicalInteraction` carries only the source and a world contact point, with no kind
  enumeration. Impact, adding velocity, is the only kind so far; pressure or heat would be new kinds, not new fields.
- **Receivers.** `IPhysicalInteractionReceiver` is tagged and interprets a source itself: it creates a suitable
  interaction, relays notification and returns the interaction, or nothing for a source it doesn't support. There is
  no receive result; rejection reasons, magnitudes and routing are future concerns.
- **Body parts.** Each body part the physical rig generates (see [Physical Body](../player-body.md#physical-body)) is
  a receiver with its bone, tags and owning rig. On an impact it emits one receipt carrying the interaction, the bone
  index and a snapshot of its tags, and keeps no history. The rig forwards every receipt with the receiving part, so
  consumers subscribe once per character.
- **Props.** Dynamic props carry a rigid-body impact receiver that turns an impact into a receipt and an impulse on
  its rigid body.
- **Hand impacts.** The hand interaction channel on the IK hand target is the impact source; it delivers itself to a
  receiver on the contacted body, its children or its parent, without a separate relay area or extra hand shape. It
  skips approach-protected bodies (see [Grab Lifecycle](grab-lifecycle.md#approach)).

Receiving changes nothing else: no reaction, IK, haptics or routing follows, and raw XR hand tracking is never
modified.

## Contact Sensing

Contact sensing gives every receiver the same objective account of what touched it, from the receiver's side. The
player and NPCs use the same components and contracts.

### Contact Sources

Body-part receivers are kinematic, and kinematic bodies report no contacts in Godot, so detection is driven from the
other side: a `ContactSource` sweeper moves query shapes each physics tick and finds receiver-eligible bodies. A
sweeper hands each raw observation straight to the receiver body it touched; it never owns delivery or payload
meaning, and may also act as an interaction source.

- **Hands.** Each character hosts one sweeper per hand, for the player and NPCs alike. Its query shapes are the hand
  descriptors from the body collider profile plus the hand target's own collision shapes, including mirrored finger
  shapes, as query-only geometry riding the hand target. They add no collider, so hand collision is unchanged. The
  sweepers live outside the hand target, because an inactive IK target disables its whole subtree while the animated
  hand keeps touching things. A character touching itself goes through the same sensing path; the player's hand
  self-contact exceptions limit which of its own parts a hand can reach (see
  [Physical Body](../player-body.md#physical-body)).
- **Held objects and feet.** Any body, such as a carried stick or a foot, can carry a sweeper; a held object's
  shapes may change at runtime and the sweeper picks up the new geometry (see [Current Gaps](index.md#current-gaps)).
- **Receivers.** Generated body parts are receivers. World surfaces and props opt in by joining the
  `contact_receiver` group, which is the eligibility contract; any collision-layer arrangement behind the queries is
  an implementation detail. A self-hosting world receiver feeds the monitor it hosts.

### Raw Contacts

All query shapes of one sweeper against one receiver body form one contact, with a stable identity and a Begin,
Update and End lifecycle.

- **Identity.** A contact is keyed by the pair: the sweeper, and the receiver body within its monitor. Which of the
  sweeper's shapes touch, and how many, can change from tick to tick without breaking the contact; it continues with
  Updates. Touching a different receiver body, such as moving from cheek to neck proxy, is a different pair: the old
  contact ends and a new one begins.
- **Lifecycle.** Begin on the first tick a pair is detected; Update on every later tick it is still detected; End on
  the first tick it is not. There is no grace period, so a pair detected again later is a new contact with a new
  identity and a fresh classification.
- **Measurements.** Each update carries objective measurements only. The contact point is the centroid of the
  pair's hit points, the normal comes from the deepest hit, and penetration depth is that deepest hit's. It also
  carries relative velocity, derived from the counterpart's and receiver's velocities; press rate, the closing speed
  along the normal; tangential slip speed; duration so far; and breadth, the greatest distance between hit points.
  No classification happens below this line.

The raw stream is internal to the monitor. Validation reads it through recorded snapshots of recent raw events.

### Monitor And Delivery

Each character has one `ContactMonitor`. Body parts are wired to it once, when the rig generates them, and forward
their observations with their owner's identity, so no contact searches for a hub. Character and world receivers share
one path: sweeper, receiver body, monitor. The monitor turns contact points into bone-local space, runs one
classification state machine per active contact and emits classified events.

### Classification

The monitor emits a `ContactEvent` only when a contact's class changes, never per tick, so steady contact produces no
stream. There are exactly five classes:

| Class           | Indicative meaning                                                                          |
|-----------------|---------------------------------------------------------------------------------------------|
| Impact / Hit    | Decided at Begin from approach speed.                                                       |
| Touch           | The default for a gentle begin.                                                             |
| Press           | Sustained or increasing pressure into the receiver.                                         |
| Caress / Stroke | Confirmed after a window of sliding motion; may revise an earlier Touch, as one transition. |
| Rest / Lean     | Prolonged, settled contact.                                                                 |

**Precedence.** The entry class is decided once, at Begin: Hit if the approach speed reaches the impact threshold,
otherwise Touch. After that, three conditions are tracked on every update, each with its own continuous timer that
restarts whenever the condition lapses:

- **settled**: relative speed at or below the settled threshold;
- **pressing**: penetration depth or press rate at or above its threshold;
- **sliding**: tangential slip at or above the caress threshold.

When a timer fills its window, the first applicable change wins, in this order:

1. Any class except Rest becomes **Rest** once settled long enough.
2. **Touch** becomes **Caress** once sliding long enough.
3. **Touch** or **Hit** becomes **Press** once pressing long enough.

Rest is final for the contact, and Caress can only settle into Rest. Press can still settle into Rest but never
becomes Caress, and Hit never becomes Caress. Settled and sliding can't both hold at once, because the settled
threshold must stay below the slip threshold. Intensity follows the class: approach speed at Begin for Hit and Touch,
penetration depth for Press and Rest, and slip speed for Caress, each measured when the class is entered.

Grab is never a class (see [Key Decisions](index.md#key-decisions)). Thresholds and windows are exported on the
monitor; their values are not normative, and unset values keep the code defaults. They are validated once, when the
monitor initialises: every value must be finite and positive and the settled-speed threshold must be below the
caress slip-speed threshold, and an unusable value fails at once rather than counting as unset.

### Contact Events

A `ContactEvent` is immutable and self-describing, so a future perception bridge can wrap it without re-deriving
context. It carries the class and the previous class, an intensity suited to the class, the receiving body part and
regions, the counterpart (the contacting entity and, when it belongs to a character, that owner), the direction as a
normal in the contacted bone's space, the duration, and an optional authored description that stays empty unless
authored. World-space data stays on the raw layer. Delivery is receiver-only: there is no "did my hit land" feedback
to the toucher.

### Regions

Regions refine where on a body part contact landed, such as the right cheek rather than the head. They are named,
tagged annotation volumes authored in a source scene referenced by a `ContactRegionProfile`, a sibling of the body
collider profile that resolves bones the same way: from the nearest bone-attachment ancestor. The profile refers to
its scene by path, so it never forms a resource cycle with the scene that hosts its monitor. Regions create no
bodies, shapes or collision presence.

When it builds an event, the monitor turns the contact point at that moment into the bone space of the receiving
body part. It then tests that point only against the regions anchored to that part's bone. A region may extend
beyond its body part's collider, but only contact points on that part's own collider can ever fall inside it. Contact
on a neighbouring body part is tested against that part's regions, never against a region that merely overlaps it in
space. Because each event resolves its own point, a sliding contact may report different regions on later
transitions.

Matches are ordered by authored priority, then smaller volume, then name. All matches are reported, with the first
marked primary. Contact matching no region reports the body part alone.

## Physical Response Direction

Nothing reacts to contact yet; reactions, audio, haptics and mind perception are future consumers of contact events.
When they arrive, they build on these rules:

- **Pipeline home.** Reactions enter the hand and head target pipeline as contributors between source intent and
  actuation, then reintegrate with animation through recovery (see
  [Target Pipeline](../player-body.md#target-pipeline)).
- **Actuators compose.** Chains, joints, grabs and collisions combine rather than switch modes: a chained hand still
  collides with walls and bodies within the chain's reach.
- **Tracking stays authoritative.** Raw XR tracking remains the player's input. Only virtual response targets, and
  brief XR origin compensation, may be displaced, and only behind comfort gates and validation.
- **Sensing stays separate.** Body proxies and sweepers only sense; response logic lives elsewhere, and the rig never
  depends on IK.
- **Soft by default.** Holds on characters use compliance in IK space rather than rigid physics; reactions are capped
  and decay; heavy simulation, real joints and ragdolls are opt-in, for incapacitated NPCs and props.

## Physics Chain

A reusable chain built in the editor and at runtime from repeated link scenes.

- **Links.** A configurable number of rigid-body links, two or more, each turned 90 degrees about the chain's local
  Z axis from the last so they interlock. Links have scaled mass, collide with the environment and are contact
  receivers, so hands can push and strike them.
- **Joints.** Each pair of links is joined by rotation-limited joints, cone-twist by default, with a limited hinge as
  the alternative where the physics backend doesn't enforce cone limits. Joints are paired at both interlock ends,
  which bounds the slack a single pivot accumulates under tension. Linked links ignore each other, joints are damped,
  and swing limits keep links interlocked. Stability never relies on soft-limit settings Jolt ignores.
- **Ends.** The first and last links expose named attachment markers at their outer ends. Optional bodies can be
  attached to either end, at an optional anchor on the body.
- **Why limited joints.** Free-rotation pins let links straighten under load: a chain holding a 5 kg weight stretched
  from about 0.78 m to 0.88 m and the weight dropped. Limited, paired joints keep the span growth under 15%.
