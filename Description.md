# Short description

Create a daytime checkpoint save with one hotkey. Unlike other quicksave mods, this isn’t a true save-anywhere quickload system. It uses Stardew Valley’s normal save flow first, then tells Multi Save - Continued to create a backup checkpoint. Reload starts from 6:00 AM with your saved progress kept.

[b]MultiSave Checkpoint[/b] is a small companion mod for [b]Multi Save - Continued[/b] that gives you a safer way to make a checkpoint during the day.

Press the hotkey, the game runs through its normal save process, and then the mod asks [b]Multi Save - Continued[/b] to create a backup save point right after that save finishes.

[b]So this mod is not like other quicksave mods.[/b]

It does [b]not[/b] try to restore the game at the exact same tile, second, animation frame, or menu state where you pressed the hotkey. It also does [b]not[/b] add a full quickload system.

Instead, it works like this:

[list]
[*]you press the hotkey during the day
[*]Stardew Valley does a normal save
[*]after that, Multi Save - Continued creates a checkpoint backup
[*]when you load that save later, you start from [b]6:00 AM / bed like a normal save[/b]
[*]but the progress you saved is still there
[/list]

That means this mod behaves more like a [b]safe checkpoint system[/b] than a traditional save-anywhere mod.

[b]Why make it this way?[/b]

A lot of quicksave-style mods try to restore the exact same position and exact same moment you saved in. That can be more invasive and more likely to conflict with game state, map state, events, NPC schedules, or other mods.

This mod takes a simpler and safer approach:

[list]
[*]use the game’s own normal save flow first
[*]then let Multi Save - Continued create the backup
[/list]

That makes it a better fit for players who want a practical mid-day checkpoint without turning the game into a full save/load-at-any-moment system.

[b]What it does[/b]

[list]
[*]lets you create a checkpoint during the day with a hotkey
[*]uses Stardew Valley’s normal save process
[*]creates a Multi Save backup right after saving
[*]keeps normal overnight saves working as usual
[*]supports Generic Mod Config Menu for changing settings in-game
[/list]

[b]What it does not do[/b]

[list]
[*]it does not quickload
[*]it does not restore you to the exact same tile/time/frame
[*]it is not meant to replace the game’s normal overnight save behavior
[/list]

[b]Default hotkey[/b]

[list]
[\*][b]F6[/b]
[/list]

[b]Requirements[/b]

[list]
[*]SMAPI
[*]Multi Save - Continued
[*]Generic Mod Config Menu [i](optional)[/i]
[/list]

[b]Good to know[/b]

If you want an exact “resume from the exact instant I pressed save” kind of mod, this is not that.

If you want a more stable “save my progress now, then safely come back to it later” kind of mod, this is exactly what this mod is for.

[b]Version 1.0.0 Changelog[/b]

[list]
[*]Initial public release
[*]Added daytime checkpoint saving with a hotkey
[*]Uses Stardew Valley’s normal save flow before creating a checkpoint
[*]Integrates with Multi Save - Continued to create the backup save point
[*]Added Generic Mod Config Menu support
[*]Added configurable hotkey support
[*]Keeps normal overnight saves unchanged
[*]Designed as a checkpoint-style save system, not a true save-anywhere quickload mod
[/list]
