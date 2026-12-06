# Content Packs

## Purpose

AlleyCat ships no game content of its own: authors build their games as content packs
([Vision](vision.md)). Content packs let an author's game replace the built-in content without changing the game
itself, choose the scene it opens with and the language its characters speak. This serves
[A Platform For Authors](vision.md#a-platform-for-authors). The public build still starts and plays with no pack
installed, using small built-in fallback content.

Setting up a pack is described under [For Authors](#for-authors); launch syntax is in the developer README's
[Launch Options](../../README.md#-launch-options).

## Player Experience

### Choosing What Starts

- With no content pack installed, the game starts and plays with the built-in fallback content.
- An installation can name a default pack. With no other choice made, the game starts that pack.
- A command-line option names a pack to start, and takes priority over the default pack.
- A separate command-line switch ignores both the default pack and a pack named at launch, and starts the built-in
  fallback content, for example to tell a pack problem from a game problem.
- If the default pack's start scene file is missing (the scene the pack names, or its conventional start scene when
  it names none), the game starts the built-in fallback content instead. A missing start scene is the only problem
  that falls back.
- The selected pack applies to the whole session. How the start scene is then loaded and entered is described in
  [Game Shell](game-shell.md#starting-the-game).

### For Authors

- A pack starts from its conventional start scene unless the author names a different start scene for the pack. A
  named start scene wins even when the conventional one also exists, so existing packs that name nothing keep
  working.
- A pack may declare one spoken language. The player is transcribed and characters speak in that language with no
  further setup; built-in content, and any pack that declares nothing, speaks English. English and Korean are
  supported. The effect on speech is described in [Speech](speech.md#for-authors).
- Two kinds of authored resource follow the selected content:
  - **Lore**, including dialogue examples, comes only from the selected pack, or from the built-in content when no
    pack is selected. A pack does not inherit built-in lore.
  - **Animation variants** that a character selects can come from the built-in content or the selected pack, never
    from another pack.

  Folder layouts are in [Stories And Lore](../engineering/stories-and-lore.md#content-layout) and
  [Character Movement](../engineering/character-movement.md#animation-catalogue).

#### Setting Up a Pack

Authors edit two resources, both created in the Godot editor so the script reference and UID are filled in. Where each
file lives is in [Content Layout](../engineering/content-packs.md#content-layout).

- The **selection manifest** (`ContentManifest`) names the installation's default pack in `DefaultPackId`.
- The optional **pack manifest** (`ContentPackManifest`, `manifest.tres` at the pack's root) holds the pack's start
  scene and spoken language. Either may be left out:
  - `StartScene` is a scene-file picker. A path relative to the pack's root, or a full `res://` path, names the start
    scene; blank keeps the conventional one.
  - `Language` is `en` or `ko`, in any case and with or without a region (`ko-KR`); blank means English.

A pack manifest declaring both, in outline:

```ini
[gd_resource type="Resource" script_class="ContentPackManifest" format=3]

[ext_resource type="Script" path="res://src/Core/Content/ContentPackManifest.cs" id="1_packmanifest"]

[resource]
script = ExtResource("1_packmanifest")
StartScene = "scenes/intro.tscn"
Language = "ko"
```

## Limits

- A pack named at launch never silently falls back to the built-in content.
- A pack that declares an unsupported spoken language is not played in another language (see
  [Current Gaps](#current-gaps)).
- There is no in-game menu for choosing a pack or language, and no switching packs or languages during a session.
- Declaring a language does not translate anything. Authors write their prompts and lore in the language they
  declare.
- Packs declare only their content's language, never which speech services or models to use.
- The game does not package, distribute, version or sign packs.

### Current Gaps

- A pack that declares an unsupported spoken language still starts, but characters' minds cannot start, the
  player's speech is not transcribed, and characters' animation set-up fails.

## Design

See the [Content Packs engineering page](../engineering/content-packs.md).
