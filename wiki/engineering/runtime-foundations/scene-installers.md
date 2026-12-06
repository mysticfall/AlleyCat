# Runtime Foundations: Scene Installers

This page belongs to [Runtime Foundations](index.md). Installers assemble scene modules from authored template
scenes, so reusable topology and node references stay inspectable in the editor instead of being encoded in code.
Code copies, rebases and validates; it does not invent topology. The character-specific rules are in
[Characters: Installation](../characters.md#installation).

## Contract

`ISceneInstaller` installs into a typed context. The generic context holds only the target root and a metadata
namespace. A template context adds the instantiated template root, an optional baseline root and the
target scene's override state; domain contexts, such as the character rig context, add their own typed dependencies.
There is no type-erased service bag.

## Coordinator And Children

A root installer, the coordinator, owns the template asset. It instantiates the template and baseline, captures the
target's override state before any child changes the target, builds the typed context and delegates to ordered child
installers. It frees both instances when installation ends. It copies nothing itself and owns no placement settings.

Each child owns its target parent, binding, metadata, idempotency and copy mode. The modes are the template root, the
template root's children, a selected node or a selected node's children, with the selected node given by a path
relative to the template root. A missing source path or target parent fails the child. Children have no template or
resource asset settings of their own and fail clearly without the context they need. Composition is explicit:
a coordinator runs exactly the child installers it lists, in order, and installers are never found by reflection,
scanning or a fallback to whatever children happen to be present (not yet the case for the character role
coordinator; see [Current Gaps](index.md#current-gaps)). Only coordinators install automatically at runtime.

## Copy And Rebase

A copied node keeps its template transform and receives every exported property of the template node. A property is
copied when the target node has a writable property of the same name that accepts the value, and the target scene
has not set it (see [Target-Scene Precedence](#target-scene-precedence)). Values are copied as they are, except node
references, which are rebased.

- **Rebasing.** A reference to a node outside the template is kept. A reference inside it maps first to the copy of
  that node made in the same batch, including copies of siblings, then to the target equivalent (see
  [Finding Target Equivalents](#finding-target-equivalents)). Mapping is built before copied nodes enter the live
  tree, so no lifecycle callback sees a stale reference.
- **Unresolved references.** After installation, no installed node may still reference a node of the template
  instance, which is freed. Such a reference is cleared, or installation fails clearly when the installer marks it as
  required. Not yet implemented; see [Current Gaps](index.md#current-gaps).
- **Inactive modifiers.** Copied skeleton modifiers enter the tree inactive, with no influence, so a pose solver never
  runs before its owner has bound and enabled it.
- **Scope.** Rebasing only translates between template and target roots; it is not where wiring is encoded.
  Installers avoid absolute paths and concrete model names. Metadata bindings remain only as an escape hatch for
  wiring that cannot be serialised.
- **Editor saving.** In the editor, copied nodes are owned by the edited scene, so the result is saved with it.

## Reinstall

Installation is additive, idempotent and safe alongside other installers on the same root. Every installed node is
marked as installed by its installer, identified by the installer node's path (or name outside the tree) under the
context's metadata namespace; there are no stable IDs. Clearing an installer's output removes the nodes it marked;
a role coordinator clears everything any installer marked.

A template node whose name already exists under the target parent is reused, not copied again. The existing node must
be of the template node's type or a subtype, or installation fails. A reused subtree is reconciled against the current
template: children are matched by name and by the same type rule, missing descendants are copied in, and transforms and
exported properties refresh under precedence. Installer-owned output and other installers' output are kept.

## Target-Scene Precedence

Precedence protects what the target scene itself authored.

- **Capture.** The coordinator loads the packed scene the target root was instantiated from and reads its own scene
  state: for each node it records, by path relative to the root, the names of the properties it serialises. This is
  only the scene's local layer; values inherited from a base scene or an instanced model are not in it.
- **Fallback.** A target without a source scene, or whose scene cannot be loaded, has no overrides, so the template
  wins everywhere.
- **Rule.** A property counts as authored when the target scene serialises that exact node and property. An authored
  transform or exported property on a reused node, or on the target root, is never written by the template.
  Everything else refreshes from the template, and new nodes arrive with complete template state.
- **Independence.** Precedence ignores installer ownership metadata. Runtime changes and earlier template values
  never count as authored, and there is no three-way merge.

## Baseline

A baseline is the scene the template is built on, such as the imported model it extends. It applies only to the two
children copy modes; copying the template root or a selected node always copies.

- **Equivalence.** A template child has a baseline equivalent when the baseline has a node at the same path relative
  to its root, with the same name, and the two types are compatible: one is the other's type or a subtype. Inside a
  baseline-shared subtree, descendants are paired level by level the same way, by name and compatible type.
- **Copying.** Template children with an equivalent are not copied, so content the target already owns is never
  duplicated. Children without one are copied as usual. With no baseline, everything selected is copied.
- **Deltas.** For each paired node, and each paired descendant, the template's differences from the baseline are
  applied to the target equivalent. A transform is applied when template, baseline and target are all 3D nodes and
  the template's transform differs from the baseline's. An exported property is applied when the baseline node has a
  property of the same name and declared type whose value differs; one the baseline lacks counts as unchanged.
  Values compare by equality, which for resources and other engine objects means the same object. A resource
  embedded in the template is a separate object from the baseline's, so it always counts as changed and is applied,
  unless the target scene set its own.
  Applied values follow the copy and precedence rules above, so target-authored values still win.
- **Limits.** Nodes the template adds or removes inside a baseline-shared subtree are not propagated. Only paired
  nodes receive deltas.

## Finding Target Equivalents

Rebasing and baseline deltas find a template node's counterpart in the target the same way:

1. The node at the same path relative to the target root.
2. For a direct child of the template root: the target root's one child that contains a skeleton anywhere beneath it.
   This lets a model container named differently in the target still match.
3. For a deeper node: the path without its first segment, looked up under each child of the target root; exactly one
   child must match.

The shared motion runtime may move a character's skeleton to its own native mount. Core installation code has no
knowledge of that: the motion runtime supplies the extra lookup for paths through the moved skeleton (not yet the
case; see [Current Gaps](index.md#current-gaps)).

When no candidate or more than one is found, there is no equivalent. A baseline delta is then skipped silently, as it
is when the equivalent's type is incompatible, and a reference is left unresolved.

## Editor Installation

Installers can also run in the editor through an inspector trigger, so the assembled result can be inspected and
tested; there is no separate bake mode. Before installing, the editor path clears the installer's previous output.
Undo is coarse: it clears installer-owned output, and redo reinstalls it, without preserving node identity.
