# MultiSave Checkpoint - Quicksave Edition

MultiSave Checkpoint - Quicksave Edition creates a **live checkpoint** by triggering **DeLiXxN's QuickSave**, copying that QuickSave into the current vanilla save slot, and then asking **recon88's Multi Save - Continued** to create a backup from that fresh state. The mod is focused on live checkpoints only. :contentReference[oaicite:0]{index=0} :contentReference[oaicite:1]{index=1}

## What it does

When you press the checkpoint hotkey, the mod:

1. starts a QuickSave
2. waits for QuickSave to finish
3. copies the QuickSave files into the current main save slot
4. calls the Multi Save - Continued backup hook
5. writes a live checkpoint marker for restore flow

If the game crashes or power goes out after the checkpoint is created, the restore flow can load that live checkpoint back in.

## Required mods

- **QuickSave (Save Midday)**
- **Multi Save - Continued**

## Optional mod

- **Generic Mod Config Menu**  
  Used only for editing the hotkey and HUD message setting in-game.

## Features

- one-button live checkpoint saves
- short HUD messages
- detailed SMAPI log messages with step codes
- auto-load support for live checkpoint restore
- temporary stripping of known QuickSave-incompatible locations before save

## Config

Current config options:

- **Save key**  
  The keybind used to create a checkpoint.
- **Show HUD messages**  
  Shows short in-game status messages.

## Build

This project can be built with:

```bash
dotnet build -c Release -p:EnableModDeploy=false
```

If `StardewValley.targets` is already set up in your user directory, that command is enough for normal Release builds.

## How the checkpoint flow works

### Save flow

1. Player presses the checkpoint key.
2. The mod checks that:
   - the world is ready
   - the player is the host
   - QuickSave is available
   - Multi Save backup hook is available
   - QuickSave is not already busy

3. The mod temporarily removes known incompatible locations.
4. The mod calls `QuickSave.TrySave(...)`.
5. When QuickSave finishes, the mod:
   - syncs `Quicksave` into the current save slot
   - syncs `Quicksave_SaveGameInfo` into `SaveGameInfo`
   - calls the Multi Save backup hook

6. The mod restores stripped locations and returns to idle state.

### Restore flow

If a live checkpoint marker is present on load, the mod can trigger a QuickSave load to restore the live checkpoint.

## SMAPI log codes

The mod uses stage-based log codes to make failures easier to identify.

### Init

- `MSC-INIT-*`
  Startup and detection logs

### Precheck

- `MSC-PRE-*`
  Blocked before save starts

### QuickSave

- `MSC-QS-*`
  QuickSave start, timeout, or completion problems

### Sync

- `MSC-SYNC-*`
  Problems copying QuickSave into the main save slot

### Multi Save

- `MSC-MS-*`
  Problems invoking Multi Save backup

### Load

- `MSC-LOAD-*`
  Live checkpoint restore flow

## Common failure cases

### `MSC-PRE-003`

QuickSave API was not found.
Check that QuickSave is installed and loaded.

### `MSC-PRE-004`

Multi Save backup hook was not found.
Check that Multi Save - Continued is installed and that its internal backup hook is still compatible.

### `MSC-QS-005`

QuickSave refused to start.
Usually caused by current game state, menu state, or another mod blocking save.

### `MSC-SYNC-004`

QuickSave finished, but the expected QuickSave files were not found.
This usually means QuickSave saved somewhere unexpected, the files were cleaned up too early, or the save did not complete correctly.

### `MSC-MS-001` / `MSC-MS-002`

QuickSave worked, but the Multi Save backup stage failed.
Check the full exception in the SMAPI log.

## Source layout

- `ModEntry.cs`
  Main workflow coordinator
- `Infrastructure/ModConstants.cs`
  mod IDs, filenames, timeouts, known constants
- `Models/CheckpointWorkflowState.cs`
  workflow state enum
- `Models/RemovedLocationEntry.cs`
  stripped location record
- `Models/CheckpointPaths.cs`
  grouped save-path model
- `Services/CheckpointStorage.cs`
  save-slot path handling, file sync, live marker handling
- `Services/LocationCompatibilityGuard.cs`
  strips and restores known incompatible locations
- `Services/ModIntegrationManager.cs`
  QuickSave API and Multi Save hook resolution
- `Services/PlayerNotifier.cs`
  HUD message helper
- `Services/GmcmRegistrar.cs`
  GMCM config registration
- `i18n/default.json`
  player-facing text

## Notes for future maintenance

- Keep user-facing messages short.
- Keep SMAPI errors detailed and coded.
- Avoid changing the checkpoint sequence:
  - QuickSave
  - sync into vanilla slot
  - Multi Save backup

- If QuickSave or Multi Save updates their APIs, check:
  - QuickSave API availability
  - Multi Save backup hook resolution
  - expected save file names and paths

## Credits

Built for a simple goal: make a fast emergency checkpoint so progress is protected against crashes and load shedding.
