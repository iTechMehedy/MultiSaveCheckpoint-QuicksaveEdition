# Multi Save Checkpoint - QuickSave Edition

Multi Save Checkpoint - QuickSave Edition creates a live checkpoint by triggering QuickSave, validating that QuickSave wrote fresh files, syncing those files into the vanilla save slot, and then asking Multi Save - Continued to create a backup from that state.

This edition is for players who specifically want QuickSave-based live checkpoint behavior. It is separate from the Standard Edition.

Do not install both editions at the same time unless you intentionally disable one and use separate hotkeys.

## Required mods

- QuickSave
- Multi Save - Continued

## Optional mod

- Generic Mod Config Menu

## Main flow

1. Press the checkpoint key, or let automatic backups start after the configured interval.
2. The mod checks required APIs, multiplayer host status, conflicts, menus/events, and unsafe locations.
3. The mod starts QuickSave.
4. The mod waits for QuickSave's `SavedEvent`.
5. The mod validates that the QuickSave files are fresh.
6. The mod backs up the vanilla save files.
7. The mod copies QuickSave files into the vanilla save slot.
8. The mod calls Multi Save - Continued's backup hook.
9. If the backup succeeds, the mod writes a live checkpoint marker.
10. If the backup fails, the mod can roll back the vanilla save files.

## Restore flow

If a live checkpoint marker exists when the save loads, the mod can trigger QuickSave load automatically. The marker is deleted after SMAPI `SaveLoaded` or QuickSave's `LoadedEvent` confirms that the checkpoint loaded successfully.

## Config

- `EnableMod`: turn the mod on or off.
- `SaveKey`: checkpoint hotkey.
- `ShowHudMessages`: show short HUD messages.
- `EnableAutomaticBackups`: automatically create checkpoint backups while playing.
- `AutomaticBackupIntervalMinutes`: automatic backup interval in minutes, from 2 to 15. Default: 5.
- `AutoLoadLiveCheckpoint`: auto-load pending live checkpoint markers.
- `DeleteMarkerOnNormalSave`: clear the live marker after a normal save.
- `BlockStandardEditionConflict`: block this edition if the standard edition is also installed.
- `RestoreVanillaFilesIfBackupFails`: roll back vanilla files if Multi Save backup fails after sync.
- `ButtonCooldownMilliseconds`: delay between checkpoint attempts.
- `QuickSaveTimeoutSeconds`: max time to wait for QuickSave.
- `QuickSaveEventGraceMilliseconds`: grace period after QuickSave stops saving while waiting for `SavedEvent`.
- `AutoLoadTimeoutSeconds`: max time to wait for QuickSave load confirmation.
- `QuickSaveFreshnessToleranceMilliseconds`: tolerance used when checking whether QuickSave files are fresh.
- `FileCopyRetryCount`: retry count for file copy operations.
- `FileCopyRetryDelayMilliseconds`: delay between copy retries.

## Build

This project can be built with:

```bash
dotnet build -c Release -p:EnableModDeploy=false
```

## SMAPI log code groups

- `MSC-INIT-*`: startup diagnostics
- `MSC-PRE-*`: preflight checks
- `MSC-QS-*`: QuickSave workflow
- `MSC-SYNC-*`: file sync and marker handling
- `MSC-MS-*`: Multi Save backup
- `MSC-LOAD-*`: live checkpoint restore
- `MSC-AUTO-*`: automatic backup scheduler
- `MSC-COMPAT-*`: temporary compatibility stripping

## Notes

Do not install this edition together with the **Multi Save Checkpoint - Standard Edition** unless you disable the conflict guard and use separate hotkeys.

If rollback ever fails, keep any `.mscq.bak` files until you have manually recovered or confirmed the save is safe.
