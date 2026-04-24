using System;
using System.IO;
using MultiSaveCheckpointQuicksaveEdition.Infrastructure;
using MultiSaveCheckpointQuicksaveEdition.Models;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpointQuicksaveEdition.Services;

internal sealed class CheckpointStorage
{
    private readonly IMonitor monitor;
    private bool liveMarkerConsumedThisSession;

    public CheckpointStorage(IMonitor monitor)
    {
        this.monitor = monitor;
    }

    public bool LiveMarkerConsumedThisSession => this.liveMarkerConsumedThisSession;

    public string GetCurrentSaveFolderName()
    {
        return this.GetPaths().SaveFolderName;
    }

    public string GetCurrentSaveDirectoryPath()
    {
        return this.GetPaths().SaveDirectoryPath;
    }

    public bool HasLiveCheckpointMarker()
    {
        return File.Exists(this.GetPaths().LiveCheckpointMarkerPath);
    }

    public void ResetSessionState()
    {
        this.liveMarkerConsumedThisSession = false;
    }

    public void MarkLiveCheckpointAvailable()
    {
        CheckpointPaths paths = this.GetPaths();
        Directory.CreateDirectory(paths.SaveDirectoryPath);
        File.WriteAllText(paths.LiveCheckpointMarkerPath, "LiveCheckpoint");

        this.liveMarkerConsumedThisSession = true;
        this.monitor.Log($"[MSC-SYNC-006] Wrote live checkpoint marker to '{paths.LiveCheckpointMarkerPath}' and marked it consumed for the current session.", LogLevel.Trace);
    }

    public void DeleteLiveCheckpointMarker(string reason)
    {
        string markerPath = this.GetPaths().LiveCheckpointMarkerPath;
        if (!File.Exists(markerPath))
            return;

        try
        {
            File.Delete(markerPath);
            this.monitor.Log($"[MSC-SYNC-007] Deleted live checkpoint marker because {reason}.", LogLevel.Trace);
        }
        catch (Exception ex)
        {
            this.monitor.Log($"[MSC-SYNC-008] Failed to delete live checkpoint marker at '{markerPath}': {ex}", LogLevel.Warn);
        }
    }

    public void MarkLiveCheckpointConsumed(bool consumed)
    {
        this.liveMarkerConsumedThisSession = consumed;
    }

    public bool TrySyncQuickSaveIntoVanillaSlot(out string error)
    {
        CheckpointPaths paths = this.GetPaths();

        if (!Directory.Exists(paths.SaveDirectoryPath))
        {
            error = $"[MSC-SYNC-003] Save directory does not exist. SaveDir='{paths.SaveDirectoryPath}'.";
            return false;
        }

        if (!File.Exists(paths.QuickSaveDataPath) || !File.Exists(paths.QuickSaveInfoPath))
        {
            error =
                "[MSC-SYNC-004] QuickSave finished, but the expected files were not found. " +
                $"QuickSaveDataExists={File.Exists(paths.QuickSaveDataPath)}, QuickSaveInfoExists={File.Exists(paths.QuickSaveInfoPath)}, " +
                $"QuickSaveData='{paths.QuickSaveDataPath}', QuickSaveInfo='{paths.QuickSaveInfoPath}', SaveDir='{paths.SaveDirectoryPath}'. This usually means QuickSave saved somewhere else, the files were cleaned up early, or the save never completed correctly.";
            return false;
        }

        try
        {
            File.Copy(paths.QuickSaveDataPath, paths.VanillaDataPath, overwrite: true);
            File.Copy(paths.QuickSaveInfoPath, paths.VanillaInfoPath, overwrite: true);
        }
        catch (Exception ex)
        {
            error =
                "[MSC-SYNC-005] Copy into the vanilla save slot failed. " +
                $"QuickSaveData='{paths.QuickSaveDataPath}', QuickSaveInfo='{paths.QuickSaveInfoPath}', VanillaData='{paths.VanillaDataPath}', VanillaInfo='{paths.VanillaInfoPath}'. " +
                $"Exception: {ex}";
            return false;
        }

        this.MarkLiveCheckpointAvailable();

        this.monitor.Log(
            "[MSC-SYNC-009] Synced QuickSave files into the vanilla save slot before creating Multi Save backup. " +
            $"VanillaData='{paths.VanillaDataPath}', VanillaInfo='{paths.VanillaInfoPath}'.",
            LogLevel.Trace
        );

        error = string.Empty;
        return true;
    }

    private CheckpointPaths GetPaths()
    {
        string saveFolderName = SaveGame.FilterFileName(Game1.GetSaveGameName(false)) + "_" + Game1.uniqueIDForThisGame;
        string saveDirectoryPath = Path.Combine(Program.GetSavesFolder(), saveFolderName);

        return new CheckpointPaths(
            SaveFolderName: saveFolderName,
            SaveDirectoryPath: saveDirectoryPath,
            QuickSaveDataPath: Path.Combine(saveDirectoryPath, ModConstants.QuickSaveFileName),
            QuickSaveInfoPath: Path.Combine(saveDirectoryPath, ModConstants.QuickSaveInfoFileName),
            VanillaDataPath: Path.Combine(saveDirectoryPath, saveFolderName),
            VanillaInfoPath: Path.Combine(saveDirectoryPath, ModConstants.VanillaSaveInfoFileName),
            LiveCheckpointMarkerPath: Path.Combine(saveDirectoryPath, ModConstants.LiveCheckpointMarkerFileName)
        );
    }
}
