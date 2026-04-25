using System;
using System.IO;
using MultiSaveCheckpointQuicksaveEdition.Infrastructure;
using MultiSaveCheckpointQuicksaveEdition.Models;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpointQuicksaveEdition.Services;

internal sealed class CheckpointStorage
{
    private const string TempSuffix = ".mscq.tmp";
    private const string BackupSuffix = ".mscq.bak";

    private readonly IMonitor monitor;
    private bool liveMarkerConsumedThisSession;

    public CheckpointStorage(IMonitor monitor)
    {
        this.monitor = monitor;
    }

    public bool LiveMarkerConsumedThisSession => this.liveMarkerConsumedThisSession;

    public string GetCurrentSaveFolderName()
    {
        return this.TryGetPaths(out CheckpointPaths? paths, out _) ? paths.SaveFolderName : "<none>";
    }

    public bool HasLiveCheckpointMarker()
    {
        return this.TryGetPaths(out CheckpointPaths? paths, out _) && File.Exists(paths.LiveCheckpointMarkerPath);
    }

    public void ResetSessionState()
    {
        this.liveMarkerConsumedThisSession = false;
    }

    public bool TryMarkLiveCheckpointAvailable(out string error)
    {
        if (!this.TryGetPaths(out CheckpointPaths? paths, out error))
            return false;

        try
        {
            Directory.CreateDirectory(paths.SaveDirectoryPath);
            File.WriteAllText(paths.LiveCheckpointMarkerPath, "LiveCheckpoint");
            this.liveMarkerConsumedThisSession = true;
            this.monitor.Log($"[MSC-SYNC-006] Wrote live checkpoint marker. MarkerPath='{paths.LiveCheckpointMarkerPath}'.", LogLevel.Trace);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"[MSC-SYNC-010] Failed to write live checkpoint marker. MarkerPath='{paths.LiveCheckpointMarkerPath}'. Exception: {ex}";
            return false;
        }
    }

    public void DeleteLiveCheckpointMarker(string reason)
    {
        if (!this.TryGetPaths(out CheckpointPaths? paths, out string error))
        {
            this.monitor.Log($"[MSC-SYNC-011] Could not delete live checkpoint marker because save paths are unavailable. Reason='{reason}'. {error}", LogLevel.Trace);
            return;
        }

        if (!File.Exists(paths.LiveCheckpointMarkerPath))
            return;

        try
        {
            File.Delete(paths.LiveCheckpointMarkerPath);
            this.monitor.Log($"[MSC-SYNC-007] Deleted live checkpoint marker. Reason='{reason}', MarkerPath='{paths.LiveCheckpointMarkerPath}'.", LogLevel.Trace);
        }
        catch (Exception ex)
        {
            this.monitor.Log($"[MSC-SYNC-008] Failed to delete live checkpoint marker. MarkerPath='{paths.LiveCheckpointMarkerPath}'. Exception: {ex}", LogLevel.Warn);
        }
    }

    public void MarkLiveCheckpointConsumed(bool consumed)
    {
        this.liveMarkerConsumedThisSession = consumed;
    }

    public bool TrySyncQuickSaveIntoVanillaSlot(
        DateTime quickSaveStartedUtc,
        TimeSpan freshnessTolerance,
        int copyRetryCount,
        TimeSpan copyRetryDelay,
        out VanillaSaveBackup? backup,
        out string error)
    {
        backup = null;

        if (!this.TryGetPaths(out CheckpointPaths? paths, out error))
            return false;

        if (!Directory.Exists(paths.SaveDirectoryPath))
        {
            error = $"[MSC-SYNC-003] Save directory does not exist. SaveDir='{paths.SaveDirectoryPath}'.";
            return false;
        }

        if (!this.ValidateFreshQuickSaveFiles(paths, quickSaveStartedUtc, freshnessTolerance, out error))
            return false;

        string tempDataPath = paths.VanillaDataPath + TempSuffix;
        string tempInfoPath = paths.VanillaInfoPath + TempSuffix;
        string backupDataPath = paths.VanillaDataPath + BackupSuffix;
        string backupInfoPath = paths.VanillaInfoPath + BackupSuffix;

        backup = new VanillaSaveBackup(
            VanillaDataPath: paths.VanillaDataPath,
            VanillaInfoPath: paths.VanillaInfoPath,
            VanillaDataBackupPath: backupDataPath,
            VanillaInfoBackupPath: backupInfoPath,
            HadVanillaData: File.Exists(paths.VanillaDataPath),
            HadVanillaInfo: File.Exists(paths.VanillaInfoPath)
        );

        try
        {
            this.DeleteIfExists(tempDataPath);
            this.DeleteIfExists(tempInfoPath);
            this.DeleteIfExists(backupDataPath);
            this.DeleteIfExists(backupInfoPath);

            this.CopyWithRetry(paths.QuickSaveDataPath, tempDataPath, overwrite: true, copyRetryCount, copyRetryDelay);
            this.CopyWithRetry(paths.QuickSaveInfoPath, tempInfoPath, overwrite: true, copyRetryCount, copyRetryDelay);

            if (backup.HadVanillaData)
                this.CopyWithRetry(paths.VanillaDataPath, backupDataPath, overwrite: true, copyRetryCount, copyRetryDelay);

            if (backup.HadVanillaInfo)
                this.CopyWithRetry(paths.VanillaInfoPath, backupInfoPath, overwrite: true, copyRetryCount, copyRetryDelay);

            this.CopyWithRetry(tempDataPath, paths.VanillaDataPath, overwrite: true, copyRetryCount, copyRetryDelay);
            this.CopyWithRetry(tempInfoPath, paths.VanillaInfoPath, overwrite: true, copyRetryCount, copyRetryDelay);

            this.DeleteIfExists(tempDataPath);
            this.DeleteIfExists(tempInfoPath);

            this.monitor.Log(
                "[MSC-SYNC-009] Synced fresh QuickSave files into the vanilla save slot. " +
                $"VanillaData='{paths.VanillaDataPath}', VanillaInfo='{paths.VanillaInfoPath}', QuickSaveStartedUtc='{quickSaveStartedUtc:O}'.",
                LogLevel.Trace
            );

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            string rollbackError = string.Empty;
            if (backup is not null && !this.TryRollbackVanillaSlot(backup, copyRetryCount, copyRetryDelay, out rollbackError))
                rollbackError = " Rollback also failed: " + rollbackError;

            error =
                "[MSC-SYNC-005] Copy into the vanilla save slot failed. " +
                $"QuickSaveData='{paths.QuickSaveDataPath}', QuickSaveInfo='{paths.QuickSaveInfoPath}', VanillaData='{paths.VanillaDataPath}', VanillaInfo='{paths.VanillaInfoPath}'. " +
                $"Exception: {ex}.{rollbackError}";
            return false;
        }
    }

    public bool TryRollbackVanillaSlot(VanillaSaveBackup backup, int copyRetryCount, TimeSpan copyRetryDelay, out string error)
    {
        try
        {
            if (backup.HadVanillaData && File.Exists(backup.VanillaDataBackupPath))
                this.CopyWithRetry(backup.VanillaDataBackupPath, backup.VanillaDataPath, overwrite: true, copyRetryCount, copyRetryDelay);
            else if (!backup.HadVanillaData)
                this.DeleteIfExists(backup.VanillaDataPath);

            if (backup.HadVanillaInfo && File.Exists(backup.VanillaInfoBackupPath))
                this.CopyWithRetry(backup.VanillaInfoBackupPath, backup.VanillaInfoPath, overwrite: true, copyRetryCount, copyRetryDelay);
            else if (!backup.HadVanillaInfo)
                this.DeleteIfExists(backup.VanillaInfoPath);

            this.monitor.Log($"[MSC-SYNC-012] Restored vanilla save files from checkpoint sync backup. VanillaData='{backup.VanillaDataPath}', VanillaInfo='{backup.VanillaInfoPath}'.", LogLevel.Warn);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"[MSC-SYNC-013] Failed to rollback vanilla save files. VanillaData='{backup.VanillaDataPath}', VanillaInfo='{backup.VanillaInfoPath}'. Exception: {ex}";
            return false;
        }
    }

    public void DeleteSyncBackup(VanillaSaveBackup backup)
    {
        this.DeleteIfExists(backup.VanillaDataBackupPath);
        this.DeleteIfExists(backup.VanillaInfoBackupPath);
    }

    private bool ValidateFreshQuickSaveFiles(CheckpointPaths paths, DateTime quickSaveStartedUtc, TimeSpan freshnessTolerance, out string error)
    {
        bool dataExists = File.Exists(paths.QuickSaveDataPath);
        bool infoExists = File.Exists(paths.QuickSaveInfoPath);
        if (!dataExists || !infoExists)
        {
            error =
                "[MSC-SYNC-004] QuickSave finished, but the expected files were not found. " +
                $"QuickSaveDataExists={dataExists}, QuickSaveInfoExists={infoExists}, QuickSaveData='{paths.QuickSaveDataPath}', QuickSaveInfo='{paths.QuickSaveInfoPath}', SaveDir='{paths.SaveDirectoryPath}'.";
            return false;
        }

        DateTime minFreshTimeUtc = quickSaveStartedUtc - freshnessTolerance;
        DateTime dataWriteUtc = File.GetLastWriteTimeUtc(paths.QuickSaveDataPath);
        DateTime infoWriteUtc = File.GetLastWriteTimeUtc(paths.QuickSaveInfoPath);

        if (dataWriteUtc < minFreshTimeUtc || infoWriteUtc < minFreshTimeUtc)
        {
            error =
                "[MSC-SYNC-014] Refusing to sync stale QuickSave files. " +
                $"QuickSaveStartedUtc='{quickSaveStartedUtc:O}', FreshnessToleranceMs={(int)freshnessTolerance.TotalMilliseconds}, " +
                $"DataLastWriteUtc='{dataWriteUtc:O}', InfoLastWriteUtc='{infoWriteUtc:O}', QuickSaveData='{paths.QuickSaveDataPath}', QuickSaveInfo='{paths.QuickSaveInfoPath}'.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private bool TryGetPaths(out CheckpointPaths paths, out string error)
    {
        if (!Context.IsWorldReady)
        {
            paths = null!;
            error = "[MSC-PATH-001] Save paths are unavailable because no save is loaded.";
            return false;
        }

        string saveName = SaveGame.FilterFileName(Game1.GetSaveGameName(false));
        if (string.IsNullOrWhiteSpace(saveName) || Game1.uniqueIDForThisGame == 0)
        {
            paths = null!;
            error = $"[MSC-PATH-002] Save paths are unavailable. SaveName='{saveName}', UniqueId={Game1.uniqueIDForThisGame}.";
            return false;
        }

        string saveFolderName = saveName + "_" + Game1.uniqueIDForThisGame;
        string saveDirectoryPath = Path.Combine(Program.GetSavesFolder(), saveFolderName);

        paths = new CheckpointPaths(
            SaveFolderName: saveFolderName,
            SaveDirectoryPath: saveDirectoryPath,
            QuickSaveDataPath: Path.Combine(saveDirectoryPath, ModConstants.QuickSaveFileName),
            QuickSaveInfoPath: Path.Combine(saveDirectoryPath, ModConstants.QuickSaveInfoFileName),
            VanillaDataPath: Path.Combine(saveDirectoryPath, saveFolderName),
            VanillaInfoPath: Path.Combine(saveDirectoryPath, ModConstants.VanillaSaveInfoFileName),
            LiveCheckpointMarkerPath: Path.Combine(saveDirectoryPath, ModConstants.LiveCheckpointMarkerFileName)
        );

        error = string.Empty;
        return true;
    }

    private void CopyWithRetry(string sourcePath, string destinationPath, bool overwrite, int retryCount, TimeSpan retryDelay)
    {
        Exception? lastException = null;
        for (int attempt = 1; attempt <= retryCount; attempt++)
        {
            try
            {
                File.Copy(sourcePath, destinationPath, overwrite);
                return;
            }
            catch (IOException ex) when (attempt < retryCount)
            {
                lastException = ex;
                System.Threading.Thread.Sleep(retryDelay);
            }
            catch (UnauthorizedAccessException ex) when (attempt < retryCount)
            {
                lastException = ex;
                System.Threading.Thread.Sleep(retryDelay);
            }
        }

        throw new IOException($"Copy failed after {retryCount} attempt(s). Source='{sourcePath}', Destination='{destinationPath}'.", lastException);
    }

    private void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
