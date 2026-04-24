# MultiSave Checkpoint

A small SMAPI companion mod for **Multi Save - Continued**.

## What this mod does

**MultiSave Checkpoint** lets you create a daytime checkpoint save with a hotkey.

When you press the hotkey:

1. Stardew Valley runs through its **normal save process**
2. after that finishes, the mod asks **Multi Save - Continued** to create a **backup checkpoint**

This gives you a safer way to save your progress during the day without adding a full quickload system.

## How it works

This mod is **not like most quicksave mods**.

It does **not** try to resume the game at the exact same tile, second, animation frame, or menu state where you pressed the save hotkey.

Instead, it works like this:

- you press the checkpoint hotkey during the day
- the game performs a normal save
- Multi Save - Continued creates a backup save point from that save
- when you load later, the game starts from **6:00 AM / bed like a normal save**
- your saved progress is still preserved

So this mod behaves more like a **checkpoint save system** than a true save-anywhere quickload mod.

## Why it works this way

Many save-anywhere / quickload mods try to restore the exact same moment you saved. That can be more invasive and more likely to conflict with game state, NPC schedules, events, map state, or other mods.

MultiSave Checkpoint takes a simpler approach:

- use the game's own normal save flow first
- then let Multi Save - Continued create the checkpoint

That makes it a safer and more practical option for players who want a daytime checkpoint without replacing Stardew Valley's normal save behavior.

## Features

- create a daytime checkpoint with a hotkey
- uses Stardew Valley's normal save process
- creates a Multi Save backup right after saving
- keeps normal overnight saves working as usual
- supports Generic Mod Config Menu for in-game settings

## What this mod does not do

- it does **not** add quickload
- it does **not** restore the exact same tile/time/frame
- it is **not** meant to replace normal overnight saves
- it is **not** a full save-anywhere resume system

## Default hotkey

- `F6`

## Requirements

- [SMAPI](https://smapi.io/)
- Multi Save - Continued
- Generic Mod Config Menu *(optional)*

## Notes

- This mod depends on **Multi Save - Continued** for the actual checkpoint backup
- Normal sleep saves are unchanged
- Midday checkpoint saving is still different from Stardew Valley's normal overnight save flow
- If a future Stardew or Multi Save update changes internal save behavior, this mod may need an update too

## Version 1.0.0

### Initial release

- added daytime checkpoint saving with a hotkey
- uses Stardew Valley's normal save flow before creating a checkpoint
- integrates with Multi Save - Continued to create the backup save point
- added Generic Mod Config Menu support
- added configurable hotkey support
- keeps normal overnight saves unchanged
- designed as a checkpoint-style save system, not a true save-anywhere quickload mod

## Build

This is a ready-to-build source project.

1. Install the .NET SDK used by current SMAPI mods.
2. Open a terminal in this folder.
3. Run:

```bash
dotnet build -c Release -p:EnableModDeploy=false
```

The built mod folder will be under:

```text
bin/Release/net6.0/
```

Copy the built `MultiSaveCheckpoint` output into your Stardew Valley `Mods` folder.
