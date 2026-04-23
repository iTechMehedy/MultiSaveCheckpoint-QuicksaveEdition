using System;
using System.IO;
using MultiSaveCheckpoint.Infrastructure;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpoint.Services;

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
        return SaveGame.FilterFileName(Game1.GetSaveGameName(false)) + "_" + Game1.uniqueIDForThisGame;
    }

    public string GetCurrentSaveDirectoryPath()
    {
        return Path.Combine(Program.GetSavesFolder(), this.GetCurrentSaveFolderName());
    }

    public bool HasLiveCheckpointMarker()
    {
        return File.Exists(this.GetLiveCheckpointMarkerPath());
    }

    public void ResetSessionState()
    {
        this.liveMarkerConsumedThisSession = false;
    }

    public void MarkLiveCheckpointAvailable()
    {
        string markerPath = this.GetLiveCheckpointMarkerPath();
        Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
        File.WriteAllText(markerPath, "LiveCheckpoint");

        this.liveMarkerConsumedThisSession = true;
        this.monitor.Log($"[MSC-SYNC-006] Wrote live checkpoint marker to '{markerPath}' and marked it consumed for the current session.", LogLevel.Trace);
    }

    public void DeleteLiveCheckpointMarker(string reason)
    {
        string markerPath = this.GetLiveCheckpointMarkerPath();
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
        string saveFolderName = this.GetCurrentSaveFolderName();
        string saveDirPath = this.GetCurrentSaveDirectoryPath();

        string quickSaveDataPath = Path.Combine(saveDirPath, ModConstants.QuickSaveFileName);
        string quickSaveInfoPath = Path.Combine(saveDirPath, ModConstants.QuickSaveInfoFileName);
        string vanillaDataPath = Path.Combine(saveDirPath, saveFolderName);
        string vanillaInfoPath = Path.Combine(saveDirPath, ModConstants.VanillaSaveInfoFileName);

        if (!Directory.Exists(saveDirPath))
        {
            error = $"[MSC-SYNC-003] Save directory does not exist. SaveDir='{saveDirPath}'.";
            return false;
        }

        if (!File.Exists(quickSaveDataPath) || !File.Exists(quickSaveInfoPath))
        {
            error =
                "[MSC-SYNC-004] QuickSave finished, but the expected files were not found. " +
                $"QuickSaveDataExists={File.Exists(quickSaveDataPath)}, QuickSaveInfoExists={File.Exists(quickSaveInfoPath)}, " +
                $"QuickSaveData='{quickSaveDataPath}', QuickSaveInfo='{quickSaveInfoPath}', SaveDir='{saveDirPath}'. This usually means QuickSave saved somewhere else, the files were cleaned up early, or the save never completed correctly.";
            return false;
        }

        try
        {
            File.Copy(quickSaveDataPath, vanillaDataPath, overwrite: true);
            File.Copy(quickSaveInfoPath, vanillaInfoPath, overwrite: true);
        }
        catch (Exception ex)
        {
            error =
                "[MSC-SYNC-005] Copy into the vanilla save slot failed. " +
                $"QuickSaveData='{quickSaveDataPath}', QuickSaveInfo='{quickSaveInfoPath}', VanillaData='{vanillaDataPath}', VanillaInfo='{vanillaInfoPath}'. " +
                $"Exception: {ex}";
            return false;
        }

        this.MarkLiveCheckpointAvailable();

        this.monitor.Log(
            "[MSC-SYNC-009] Synced QuickSave files into the vanilla save slot before creating Multi Save backup. " +
            $"VanillaData='{vanillaDataPath}', VanillaInfo='{vanillaInfoPath}'.",
            LogLevel.Trace
        );

        error = string.Empty;
        return true;
    }

    private string GetLiveCheckpointMarkerPath()
    {
        return Path.Combine(this.GetCurrentSaveDirectoryPath(), ModConstants.LiveCheckpointMarkerFileName);
    }
}
