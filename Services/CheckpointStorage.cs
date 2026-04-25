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
    private const string PreservedBackupSuffixPrefix = ".mscq.bak.old-";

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

    public bool TryCreateQuickSaveSyncJob(
        DateTime quickSaveStartedUtc,
        TimeSpan freshnessTolerance,
        int copyRetryCount,
        TimeSpan copyRetryDelay,
        out QuickSaveSyncJob? job,
        out string error)
    {
        job = null;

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

        try
        {
            this.DeleteIfExists(tempDataPath);
            this.DeleteIfExists(tempInfoPath);
            this.PreserveExistingBackupIfPresent(backupDataPath);
            this.PreserveExistingBackupIfPresent(backupInfoPath);
        }
        catch (Exception ex)
        {
            error = $"[MSC-SYNC-016] Failed to prepare temp/backup files before sync. SaveDir='{paths.SaveDirectoryPath}'. Exception: {ex}";
            return false;
        }

        VanillaSaveBackup backup = new(
            VanillaDataPath: paths.VanillaDataPath,
            VanillaInfoPath: paths.VanillaInfoPath,
            VanillaDataBackupPath: backupDataPath,
            VanillaInfoBackupPath: backupInfoPath,
            HadVanillaData: File.Exists(paths.VanillaDataPath),
            HadVanillaInfo: File.Exists(paths.VanillaInfoPath)
        );

        List<FileCopyOperation> operations = new()
        {
            new(paths.QuickSaveDataPath, tempDataPath, Overwrite: true, Description: "copy QuickSave data to temp"),
            new(paths.QuickSaveInfoPath, tempInfoPath, Overwrite: true, Description: "copy QuickSave info to temp")
        };

        if (backup.HadVanillaData)
            operations.Add(new(paths.VanillaDataPath, backupDataPath, Overwrite: true, Description: "backup vanilla save data"));

        if (backup.HadVanillaInfo)
            operations.Add(new(paths.VanillaInfoPath, backupInfoPath, Overwrite: true, Description: "backup vanilla SaveGameInfo"));

        int vanillaReplacementStartIndex = operations.Count;
        operations.Add(new(tempDataPath, paths.VanillaDataPath, Overwrite: true, Description: "replace vanilla save data"));
        operations.Add(new(tempInfoPath, paths.VanillaInfoPath, Overwrite: true, Description: "replace vanilla SaveGameInfo"));

        job = new QuickSaveSyncJob(
            paths,
            backup,
            tempDataPath,
            tempInfoPath,
            operations,
            vanillaReplacementStartIndex,
            maxAttempts: copyRetryCount,
            retryDelay: copyRetryDelay
        );

        error = string.Empty;
        return true;
    }

    public QuickSaveSyncJobStatus ProcessQuickSaveSyncJob(QuickSaveSyncJob job, out VanillaSaveBackup? backup, out string error)
    {
        backup = null;
        error = string.Empty;

        if (DateTime.UtcNow < job.NextAttemptUtc)
            return QuickSaveSyncJobStatus.InProgress;

        if (job.IsComplete)
        {
            this.FinishSuccessfulSync(job);
            backup = job.Backup;
            return QuickSaveSyncJobStatus.Succeeded;
        }

        FileCopyOperation operation = job.CurrentOperation;
        try
        {
            job.CurrentAttempt++;
            File.Copy(operation.SourcePath, operation.DestinationPath, operation.Overwrite);

            this.monitor.Log(
                $"[MSC-SYNC-017] Completed file sync step {job.OperationIndex + 1}/{job.Operations.Count}: {operation.Description}.",
                LogLevel.Trace
            );

            job.OperationIndex++;
            job.CurrentAttempt = 0;
            job.NextAttemptUtc = DateTime.MinValue;

            if (!job.IsComplete)
                return QuickSaveSyncJobStatus.InProgress;

            this.FinishSuccessfulSync(job);
            backup = job.Backup;
            return QuickSaveSyncJobStatus.Succeeded;
        }
        catch (Exception ex) when (IsRetryableCopyException(ex) && job.CurrentAttempt < job.MaxAttempts)
        {
            job.NextAttemptUtc = DateTime.UtcNow + job.RetryDelay;
            this.monitor.Log(
                $"[MSC-SYNC-018] File sync step failed; will retry. Step={job.OperationIndex + 1}/{job.Operations.Count}, Attempt={job.CurrentAttempt}/{job.MaxAttempts}, Description='{operation.Description}', Source='{operation.SourcePath}', Destination='{operation.DestinationPath}', RetryDelayMs={(int)job.RetryDelay.TotalMilliseconds}, Exception={ex.Message}",
                LogLevel.Trace
            );
            return QuickSaveSyncJobStatus.InProgress;
        }
        catch (Exception ex)
        {
            string recoveryMessage = this.AbortQuickSaveSyncJob(job, "copy step failed", out string abortError)
                ? " Sync job was aborted cleanly."
                : " Sync abort/rollback also failed. " + abortError;

            error =
                "[MSC-SYNC-005] Copy into the vanilla save slot failed. " +
                $"Step={job.OperationIndex + 1}/{job.Operations.Count}, Attempts={job.CurrentAttempt}/{job.MaxAttempts}, Description='{operation.Description}', " +
                $"Source='{operation.SourcePath}', Destination='{operation.DestinationPath}', VanillaData='{job.Paths.VanillaDataPath}', VanillaInfo='{job.Paths.VanillaInfoPath}'. " +
                $"Exception: {ex}.{recoveryMessage}";
            return QuickSaveSyncJobStatus.Failed;
        }
    }

    public bool AbortQuickSaveSyncJob(QuickSaveSyncJob job, string reason, out string error)
    {
        bool success = true;
        List<string> errors = new();

        try
        {
            if (job.HasStartedVanillaReplacement)
            {
                this.monitor.Log(
                    $"[MSC-SYNC-020] Aborting active sync job after vanilla replacement started. Attempting rollback. Reason='{reason}', Step={job.OperationIndex + 1}/{job.Operations.Count}.",
                    LogLevel.Warn
                );

                if (!this.TryRollbackVanillaSlot(job.Backup, out string rollbackError))
                {
                    success = false;
                    errors.Add(rollbackError);
                }
            }
            else
            {
                this.monitor.Log(
                    $"[MSC-SYNC-020] Aborting active sync job before vanilla files were replaced. Cleaning temp/backup files. Reason='{reason}', Step={job.OperationIndex + 1}/{job.Operations.Count}.",
                    LogLevel.Warn
                );
            }
        }
        catch (Exception ex)
        {
            success = false;
            errors.Add($"[MSC-SYNC-021] Unexpected exception while aborting sync job. Exception: {ex}");
        }

        if (!this.TryCleanupSyncFiles(job, deleteBackupFiles: !job.HasStartedVanillaReplacement || success, out string cleanupError))
        {
            success = false;
            errors.Add(cleanupError);
        }

        error = string.Join(" ", errors);
        return success;
    }

    public bool TryRollbackVanillaSlot(VanillaSaveBackup backup, out string error)
    {
        try
        {
            if (backup.HadVanillaData)
            {
                if (!File.Exists(backup.VanillaDataBackupPath))
                {
                    error = $"[MSC-SYNC-013] Cannot rollback vanilla save data because backup file is missing. BackupData='{backup.VanillaDataBackupPath}'. Keep any .mscq.bak files for manual recovery.";
                    return false;
                }

                File.Copy(backup.VanillaDataBackupPath, backup.VanillaDataPath, overwrite: true);
            }
            else
            {
                this.DeleteIfExists(backup.VanillaDataPath);
            }

            if (backup.HadVanillaInfo)
            {
                if (!File.Exists(backup.VanillaInfoBackupPath))
                {
                    error = $"[MSC-SYNC-013] Cannot rollback vanilla SaveGameInfo because backup file is missing. BackupInfo='{backup.VanillaInfoBackupPath}'. Keep any .mscq.bak files for manual recovery.";
                    return false;
                }

                File.Copy(backup.VanillaInfoBackupPath, backup.VanillaInfoPath, overwrite: true);
            }
            else
            {
                this.DeleteIfExists(backup.VanillaInfoPath);
            }

            this.monitor.Log($"[MSC-SYNC-012] Restored vanilla save files from checkpoint sync backup. VanillaData='{backup.VanillaDataPath}', VanillaInfo='{backup.VanillaInfoPath}'.", LogLevel.Warn);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"[MSC-SYNC-013] Failed to rollback vanilla save files. VanillaData='{backup.VanillaDataPath}', VanillaInfo='{backup.VanillaInfoPath}', BackupData='{backup.VanillaDataBackupPath}', BackupInfo='{backup.VanillaInfoBackupPath}'. Exception: {ex}. Keep the .mscq.bak files; they may be needed for manual recovery.";
            return false;
        }
    }

    public bool TryDeleteSyncBackup(VanillaSaveBackup backup, out string warning)
    {
        try
        {
            this.DeleteIfExists(backup.VanillaDataBackupPath);
            this.DeleteIfExists(backup.VanillaInfoBackupPath);
            warning = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            warning = $"[MSC-SYNC-019] Checkpoint succeeded, but cleanup of .mscq.bak files failed. Backup files were kept. BackupData='{backup.VanillaDataBackupPath}', BackupInfo='{backup.VanillaInfoBackupPath}'. Exception: {ex}";
            return false;
        }
    }

    private void FinishSuccessfulSync(QuickSaveSyncJob job)
    {
        if (!this.TryCleanupSyncFiles(job, deleteBackupFiles: false, out string cleanupError))
            this.monitor.Log(cleanupError, LogLevel.Warn);

        this.monitor.Log(
            "[MSC-SYNC-009] Synced fresh QuickSave files into the vanilla save slot. " +
            $"VanillaData='{job.Paths.VanillaDataPath}', VanillaInfo='{job.Paths.VanillaInfoPath}'.",
            LogLevel.Trace
        );
    }

    private bool TryCleanupSyncFiles(QuickSaveSyncJob job, bool deleteBackupFiles, out string error)
    {
        List<string> errors = new();
        this.TryDeleteForCleanup(job.TempDataPath, errors);
        this.TryDeleteForCleanup(job.TempInfoPath, errors);

        if (deleteBackupFiles)
        {
            this.TryDeleteForCleanup(job.Backup.VanillaDataBackupPath, errors);
            this.TryDeleteForCleanup(job.Backup.VanillaInfoBackupPath, errors);
        }

        if (errors.Count == 0)
        {
            error = string.Empty;
            return true;
        }

        error = "[MSC-SYNC-022] Failed to clean one or more checkpoint sync temp/backup files. " + string.Join(" ", errors);
        return false;
    }

    private void TryDeleteForCleanup(string path, List<string> errors)
    {
        try
        {
            this.DeleteIfExists(path);
        }
        catch (Exception ex)
        {
            errors.Add($"Path='{path}', Exception='{ex.Message}'.");
        }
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

    private void PreserveExistingBackupIfPresent(string backupPath)
    {
        if (!File.Exists(backupPath))
            return;

        string preservedPath = backupPath + PreservedBackupSuffixPrefix + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        File.Move(backupPath, preservedPath);
        this.monitor.Log($"[MSC-SYNC-023] Preserved existing .mscq.bak recovery file before starting a new sync. OldPath='{backupPath}', PreservedPath='{preservedPath}'.", LogLevel.Warn);
    }

    private static bool IsRetryableCopyException(Exception ex)
    {
        return ex is IOException or UnauthorizedAccessException;
    }

    private void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
