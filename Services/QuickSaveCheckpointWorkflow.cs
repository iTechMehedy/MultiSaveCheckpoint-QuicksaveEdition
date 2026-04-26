using System.Reflection;
using MultiSaveCheckpointQuickSaveEdition.Infrastructure;
using MultiSaveCheckpointQuickSaveEdition.Models;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpointQuickSaveEdition.Services;

internal sealed class QuickSaveCheckpointWorkflow
{
    private static readonly TimeSpan AutomaticBackupRetryDelay = TimeSpan.FromSeconds(60);

    private readonly IMonitor monitor;
    private readonly IManifest manifest;
    private readonly Func<ModConfig> getConfig;
    private readonly PlayerNotifier notifier;
    private readonly LocationCompatibilityGuard locationGuard;
    private readonly CheckpointStorage storage;
    private readonly ModIntegrationManager integrations;
    private readonly AutoLoadWorkflow autoLoadWorkflow;

    private CheckpointWorkflowState state = CheckpointWorkflowState.Idle;
    private DateTime lastButtonPressedUtc = DateTime.MinValue;
    private DateTime lastAutomaticBackupUtc = DateTime.UtcNow;
    private DateTime nextAutomaticBackupRetryUtc = DateTime.MinValue;
    private DateTime quickSaveStartedUtc = DateTime.MinValue;
    private DateTime? quickSaveStoppedSavingUtc;
    private QuickSaveSyncJob? syncJob;
    private VanillaSaveBackup? syncBackup;

    public QuickSaveCheckpointWorkflow(
        IMonitor monitor,
        IManifest manifest,
        Func<ModConfig> getConfig,
        PlayerNotifier notifier,
        LocationCompatibilityGuard locationGuard,
        CheckpointStorage storage,
        ModIntegrationManager integrations,
        AutoLoadWorkflow autoLoadWorkflow)
    {
        this.monitor = monitor;
        this.manifest = manifest;
        this.getConfig = getConfig;
        this.notifier = notifier;
        this.locationGuard = locationGuard;
        this.storage = storage;
        this.integrations = integrations;
        this.autoLoadWorkflow = autoLoadWorkflow;
    }

    public bool IsIdle => this.state == CheckpointWorkflowState.Idle;

    public void TryStart()
    {
        ModConfig config = this.getConfig();
        if (!config.EnableMod)
        {
            this.monitor.Log("[MSC-PRE-010] Live checkpoint hotkey ignored because the mod is disabled in config.", LogLevel.Trace);
            return;
        }

        if (!this.IsOutsideButtonCooldown())
            return;

        this.integrations.ResolveAll();

        if (!this.CanStartCheckpoint(showUserMessages: true, triggerReason: "hotkey"))
            return;

        this.lastButtonPressedUtc = DateTime.UtcNow;
        this.BeginCheckpoint("hotkey");
    }

    public void Update()
    {
        if (!this.getConfig().EnableMod)
        {
            if (this.state != CheckpointWorkflowState.Idle)
                this.CancelActiveWorkflow("mod was disabled in config");

            return;
        }

        this.ProcessSyncJob();
        this.MonitorPendingQuickSave();
        this.MonitorAutomaticBackups();
    }

    public void OnQuickSaveSaved()
    {
        if (this.state != CheckpointWorkflowState.WaitingForQuickSave)
            return;

        this.state = CheckpointWorkflowState.SyncingQuickSaveIntoVanillaSlot;
        this.syncBackup = null;
        this.syncJob = null;

        this.monitor.Log(
            "[MSC-SYNC-001] QuickSave finished. Validating and syncing fresh QuickSave files into the vanilla save slot, then calling Multi Save backup.",
            LogLevel.Info
        );

        if (!this.storage.TryCreateQuickSaveSyncJob(
            quickSaveStartedUtc: this.quickSaveStartedUtc,
            freshnessTolerance: this.getConfig().QuickSaveFreshnessTolerance,
            copyRetryCount: this.getConfig().SafeFileCopyRetryCount,
            copyRetryDelay: this.getConfig().FileCopyRetryDelay,
            job: out this.syncJob,
            error: out string syncError))
        {
            this.monitor.Log($"[MSC-SYNC-002] Checkpoint sync setup failed. {syncError}", LogLevel.Error);
            this.notifier.Warn("error.quicksave-sync-failed");
            this.ResetTransientState();
        }
    }

    public void ResetTransientState()
    {
        this.state = CheckpointWorkflowState.Idle;
        this.quickSaveStartedUtc = DateTime.MinValue;
        this.quickSaveStoppedSavingUtc = null;
        this.syncJob = null;
        this.syncBackup = null;
        this.locationGuard.RestoreStrippedLocations();
    }

    public void ResetAutomaticBackupTimer()
    {
        this.lastAutomaticBackupUtc = DateTime.UtcNow;
        this.nextAutomaticBackupRetryUtc = DateTime.MinValue;
    }

    public void CancelActiveWorkflow(string reason)
    {
        if (this.state == CheckpointWorkflowState.Idle)
            return;

        if (this.state == CheckpointWorkflowState.SyncingQuickSaveIntoVanillaSlot && this.syncJob is not null)
        {
            if (!this.storage.AbortQuickSaveSyncJob(this.syncJob, reason, out string abortError))
                this.monitor.Log(abortError, LogLevel.Error);
        }
        else
        {
            this.monitor.Log($"[MSC-STATE-002] Active QuickSave checkpoint workflow canceled. State='{this.state}', Reason='{reason}'.", LogLevel.Warn);
        }

        this.ResetTransientState();
    }

    private bool IsOutsideButtonCooldown()
    {
        return DateTime.UtcNow - this.lastButtonPressedUtc >= this.getConfig().ButtonCooldown;
    }

    private void BeginCheckpoint(string triggerReason)
    {
        DateTime now = DateTime.UtcNow;
        this.lastAutomaticBackupUtc = now;
        this.nextAutomaticBackupRetryUtc = DateTime.MinValue;
        this.state = CheckpointWorkflowState.WaitingForQuickSave;
        this.quickSaveStartedUtc = now;
        this.quickSaveStoppedSavingUtc = null;

        this.locationGuard.StripKnownQuickSaveIncompatibleLocations();

        this.notifier.Show("message.saving");
        this.monitor.Log(
            $"[MSC-QS-006] Checkpoint started. Trigger='{triggerReason}', SaveFolder='{this.storage.GetCurrentSaveFolderName()}', QuickSaveStartedUtc='{this.quickSaveStartedUtc:O}'. Waiting for QuickSave SavedEvent.",
            LogLevel.Info
        );

        if (!this.TryStartQuickSave())
            this.ResetTransientState();
    }

    private bool TryStartQuickSave()
    {
        try
        {
            bool started = this.integrations.QuickSaveApi!.TrySave(this.manifest);
            if (!started)
            {
                this.monitor.Log(
                    $"[MSC-QS-005] QuickSave.TrySave returned false. SaveFolder='{this.storage.GetCurrentSaveFolderName()}'. QuickSave refused to start.",
                    LogLevel.Warn
                );
                this.notifier.Warn("error.quicksave-blocked");
            }

            return started;
        }
        catch (Exception ex)
        {
            this.monitor.Log(
                $"[MSC-QS-004] QuickSave.TrySave threw an exception(requester='{this.manifest.UniqueID}'). SaveFolder='{this.storage.GetCurrentSaveFolderName()}'. Exception: {ex}",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-blocked");
            return false;
        }
    }

    private void MonitorPendingQuickSave()
    {
        if (this.state != CheckpointWorkflowState.WaitingForQuickSave)
            return;

        IQuickSaveApi? quickSaveApi = this.integrations.QuickSaveApi;
        if (quickSaveApi is null)
        {
            this.monitor.Log(
                $"[MSC-QS-001] Checkpoint canceled while waiting for QuickSave. The QuickSave API is missing. Expected mod id '{ModConstants.QuickSaveUniqueId}'.",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-missing");
            this.ResetTransientState();
            return;
        }

        DateTime now = DateTime.UtcNow;
        TimeSpan elapsed = now - this.quickSaveStartedUtc;

        if (!quickSaveApi.IsSaving)
        {
            this.quickSaveStoppedSavingUtc ??= now;
            TimeSpan elapsedSinceStopped = now - this.quickSaveStoppedSavingUtc.Value;

            if (elapsedSinceStopped > this.getConfig().QuickSaveEventGracePeriod)
            {
                this.monitor.Log(
                    $"[MSC-QS-002] QuickSave stopped saving but no SavedEvent arrived in time. ElapsedSinceStoppedMs={(int)elapsedSinceStopped.TotalMilliseconds}, GraceMs={(int)this.getConfig().QuickSaveEventGracePeriod.TotalMilliseconds}, SaveFolder='{this.storage.GetCurrentSaveFolderName()}'.",
                    LogLevel.Warn
                );
                this.notifier.Warn("error.quicksave-failed");
                this.ResetTransientState();
                return;
            }
        }
        else
        {
            this.quickSaveStoppedSavingUtc = null;
        }

        if (elapsed > this.getConfig().QuickSaveTimeout)
        {
            this.monitor.Log(
                $"[MSC-QS-003] QuickSave timeout. ElapsedMs={(int)elapsed.TotalMilliseconds}, TimeoutMs={(int)this.getConfig().QuickSaveTimeout.TotalMilliseconds}, SaveFolder='{this.storage.GetCurrentSaveFolderName()}'. QuickSave started, but this mod never received SavedEvent.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.quicksave-failed");
            this.ResetTransientState();
        }
    }

    private void MonitorAutomaticBackups()
    {
        ModConfig config = this.getConfig();
        if (!config.EnableAutomaticBackups || !Context.IsWorldReady || this.state != CheckpointWorkflowState.Idle)
            return;

        DateTime now = DateTime.UtcNow;
        if (now - this.lastAutomaticBackupUtc < config.AutomaticBackupInterval)
            return;

        if (now < this.nextAutomaticBackupRetryUtc)
            return;

        this.integrations.ResolveAll();

        if (!this.CanStartCheckpoint(showUserMessages: false, triggerReason: "automatic backup"))
        {
            this.nextAutomaticBackupRetryUtc = now + AutomaticBackupRetryDelay;
            this.monitor.Log(
                $"[MSC-AUTO-002] Automatic backup is due, but preflight blocked it. Will retry in {(int)AutomaticBackupRetryDelay.TotalSeconds} seconds. IntervalMinutes={config.AutomaticBackupIntervalMinutes}.",
                LogLevel.Trace
            );
            return;
        }

        this.monitor.Log(
            $"[MSC-AUTO-001] Automatic backup interval reached. Starting checkpoint. IntervalMinutes={config.AutomaticBackupIntervalMinutes}.",
            LogLevel.Info
        );
        this.BeginCheckpoint("automatic backup");
    }

    private void ProcessSyncJob()
    {
        if (this.state != CheckpointWorkflowState.SyncingQuickSaveIntoVanillaSlot || this.syncJob is null)
            return;

        QuickSaveSyncJobStatus status = this.storage.ProcessQuickSaveSyncJob(this.syncJob, out VanillaSaveBackup? backup, out string syncError);
        switch (status)
        {
            case QuickSaveSyncJobStatus.InProgress:
                return;

            case QuickSaveSyncJobStatus.Failed:
                this.monitor.Log($"[MSC-SYNC-002] Checkpoint sync failed. {syncError}", LogLevel.Error);
                this.notifier.Warn("error.quicksave-sync-failed");
                this.ResetTransientState();
                return;

            case QuickSaveSyncJobStatus.Succeeded:
                this.syncBackup = backup;
                this.CreateMultiSaveBackupAndMarker();
                return;
        }
    }

    private void CreateMultiSaveBackupAndMarker()
    {
        this.state = CheckpointWorkflowState.CreatingMultiSaveBackup;

        try
        {
            if (!this.TryCreateMultiSaveBackup())
            {
                this.HandleBackupFailureAfterSync(this.syncBackup, "backup hook was unavailable or returned false");
                return;
            }

            bool markerCreated = this.storage.TryMarkLiveCheckpointAvailable(out string markerError);
            if (!markerCreated)
            {
                this.monitor.Log(markerError, LogLevel.Warn);
                this.notifier.Warn("warning.marker-failed");
            }
            else
            {
                this.autoLoadWorkflow.SuppressNextNormalSaveCleanup(TimeSpan.FromSeconds(2));
                this.notifier.Show("message.created");
            }

            this.TryDeleteSyncBackupAfterSuccess();
        }
        catch (TargetInvocationException ex)
        {
            Exception root = ex.InnerException ?? ex;
            this.HandleBackupFailureAfterSync(this.syncBackup, $"Multi Save backup hook threw. RootException: {root}");
        }
        catch (Exception ex)
        {
            this.HandleBackupFailureAfterSync(this.syncBackup, $"checkpoint bridge failed after QuickSave sync. Exception: {ex}");
        }
        finally
        {
            this.ResetTransientState();
        }
    }

    private bool CanStartCheckpoint(bool showUserMessages, string triggerReason)
    {
        ModConfig config = this.getConfig();
        if (!config.EnableMod)
        {
            this.monitor.Log($"[MSC-PRE-000] Checkpoint start blocked because the mod is disabled in config. Trigger='{triggerReason}'.", LogLevel.Trace);
            return false;
        }

        if (!Context.IsMainPlayer)
        {
            this.monitor.Log($"[MSC-PRE-001] Checkpoint start blocked. Only the host/main player can create checkpoint saves. Trigger='{triggerReason}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.host-only");
            return false;
        }

        if (this.autoLoadWorkflow.IsActive)
        {
            this.monitor.Log($"[MSC-PRE-008] Checkpoint start blocked because live checkpoint restore is pending or active. Trigger='{triggerReason}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.live-load-blocked");
            return false;
        }

        if (Game1.activeClickableMenu is not null)
        {
            this.monitor.Log($"[MSC-PRE-011] Checkpoint start blocked because another menu is open. Trigger='{triggerReason}', ActiveMenuType='{Game1.activeClickableMenu.GetType().FullName}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.close-menus");
            return false;
        }

        if (Game1.currentMinigame is not null)
        {
            this.monitor.Log($"[MSC-PRE-012] Checkpoint start blocked because a minigame is active. Trigger='{triggerReason}', MinigameType='{Game1.currentMinigame.GetType().FullName}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.minigame");
            return false;
        }

        if (Game1.dialogueUp)
        {
            this.monitor.Log($"[MSC-PRE-013] Checkpoint start blocked because dialogue is open. Trigger='{triggerReason}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.dialogue");
            return false;
        }

        if (Game1.fadeToBlack)
        {
            this.monitor.Log($"[MSC-PRE-014] Checkpoint start blocked because a screen transition/fade is active. Trigger='{triggerReason}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.fade");
            return false;
        }

        if (Game1.eventUp || Game1.CurrentEvent is not null)
        {
            this.monitor.Log($"[MSC-PRE-015] Checkpoint start blocked because an event/cutscene is active. Trigger='{triggerReason}', EventUp={Game1.eventUp}, CurrentEventPresent={Game1.CurrentEvent is not null}.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.event");
            return false;
        }

        if (config.BlockStandardEditionConflict && this.integrations.IsStandardEditionLoaded())
        {
            this.monitor.Log(
                $"[MSC-PRE-006] Checkpoint start blocked because standard Multi Save Checkpoint is also installed. Trigger='{triggerReason}', OtherModId='{ModConstants.StandardEditionUniqueId}'. Disable one edition to avoid duplicate checkpoint behavior.",
                LogLevel.Error
            );
            this.WarnIfRequested(showUserMessages, "error.standard-edition-conflict");
            return false;
        }

        if (this.state != CheckpointWorkflowState.Idle)
        {
            this.monitor.Log($"[MSC-PRE-002] Checkpoint start blocked. Trigger='{triggerReason}', Current state is '{this.state}', expected '{CheckpointWorkflowState.Idle}'.", LogLevel.Warn);
            this.WarnIfRequested(showUserMessages, "error.already-running");
            return false;
        }

        if (this.integrations.QuickSaveApi is null)
        {
            this.monitor.Log(
                $"[MSC-PRE-003] Checkpoint start blocked. Trigger='{triggerReason}', QuickSave API not found. Expected mod id '{ModConstants.QuickSaveUniqueId}'.",
                LogLevel.Error
            );
            this.WarnIfRequested(showUserMessages, "error.quicksave-missing");
            return false;
        }

        if (this.integrations.MultiSaveBackupMethod is null)
        {
            this.monitor.Log(
                $"[MSC-PRE-004] Checkpoint start blocked. Trigger='{triggerReason}', Multi Save backup hook could not be resolved. Expected type '{ModConstants.MultiSaveTypeName}' and private static method 'SaveBackup'. LoadedModPresent={this.integrations.IsMultiSaveLoaded()}.",
                LogLevel.Error
            );
            this.WarnIfRequested(showUserMessages, "error.multisave-hook-missing");
            return false;
        }

        if (this.integrations.QuickSaveApi.IsSaving || this.integrations.QuickSaveApi.IsLoading)
        {
            this.monitor.Log(
                $"[MSC-PRE-005] Checkpoint start blocked. Trigger='{triggerReason}', QuickSave is busy. IsSaving={this.integrations.QuickSaveApi.IsSaving}, IsLoading={this.integrations.QuickSaveApi.IsLoading}.",
                LogLevel.Warn
            );
            this.WarnIfRequested(showUserMessages, "error.quicksave-busy");
            return false;
        }

        if (this.locationGuard.IsCurrentLocationKnownIncompatible(out string locationReason))
        {
            this.monitor.Log(
                $"[MSC-PRE-007] Checkpoint start blocked because the player is currently inside a known QuickSave-incompatible location. Trigger='{triggerReason}', Reason='{locationReason}', Location='{Game1.currentLocation?.NameOrUniqueName}'.",
                LogLevel.Warn
            );
            this.WarnIfRequested(showUserMessages, "error.current-location-unsafe");
            return false;
        }

        return true;
    }

    private bool TryCreateMultiSaveBackup()
    {
        MethodInfo? backupMethod = this.integrations.MultiSaveBackupMethod;
        if (backupMethod is null)
        {
            this.monitor.Log("[MSC-MS-003] Multi Save backup failed. Backup hook was null at invocation time.", LogLevel.Error);
            return false;
        }

        this.monitor.Log(
            $"[MSC-MS-004] Invoking Multi Save backup hook. DeclaringType='{backupMethod.DeclaringType?.FullName}', Method='{backupMethod.Name}'.",
            LogLevel.Trace
        );

        backupMethod.Invoke(obj: null, parameters: Array.Empty<object>());
        return true;
    }

    private void TryDeleteSyncBackupAfterSuccess()
    {
        if (this.syncBackup is null)
            return;

        if (!this.storage.TryDeleteSyncBackup(this.syncBackup, out string cleanupWarning))
            this.monitor.Log(cleanupWarning, LogLevel.Warn);
    }

    private void HandleBackupFailureAfterSync(VanillaSaveBackup? backup, string reason)
    {
        this.monitor.Log($"[MSC-MS-006] Multi Save backup failed after QuickSave sync. SaveFolder='{this.storage.GetCurrentSaveFolderName()}'. Reason: {reason}", LogLevel.Error);

        if (backup is not null && this.getConfig().RestoreVanillaFilesIfBackupFails)
        {
            if (!this.storage.TryRollbackVanillaSlot(backup, out string rollbackError))
                this.monitor.Log(rollbackError, LogLevel.Error);
        }

        this.notifier.Warn("error.multisave-backup");
    }

    private void WarnIfRequested(bool showUserMessages, string translationKey)
    {
        if (showUserMessages)
            this.notifier.Warn(translationKey);
    }
}
