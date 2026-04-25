using System;
using System.Reflection;
using MultiSaveCheckpointQuicksaveEdition.Infrastructure;
using MultiSaveCheckpointQuicksaveEdition.Models;
using MultiSaveCheckpointQuicksaveEdition.Services;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace MultiSaveCheckpointQuicksaveEdition;

public sealed class ModEntry : Mod
{
    private ModConfig config = null!;
    private PlayerNotifier notifier = null!;
    private LocationCompatibilityGuard locationGuard = null!;
    private CheckpointStorage checkpointStorage = null!;
    private ModIntegrationManager integrations = null!;
    private GmcmRegistrar gmcmRegistrar = null!;

    private CheckpointWorkflowState state = CheckpointWorkflowState.Idle;
    private DateTime lastButtonPressedUtc = DateTime.MinValue;
    private DateTime quickSaveStartedUtc = DateTime.MinValue;
    private DateTime? quickSaveStoppedSavingUtc;
    private DateTime autoQuickLoadStartedUtc = DateTime.MinValue;
    private DateTime suppressMarkerCleanupUntilUtc = DateTime.MinValue;
    private bool pendingAutoQuickLoad;
    private bool autoQuickLoadInProgress;

    public override void Entry(IModHelper helper)
    {
        this.config = helper.ReadConfig<ModConfig>();

        this.notifier = new PlayerNotifier(
            shouldShowHudMessages: () => this.config.ShowHudMessages,
            translate: this.Translate
        );

        this.locationGuard = new LocationCompatibilityGuard(
            this.Monitor,
            notifyPlayer: translationKey => this.notifier.Show(translationKey)
        );

        this.checkpointStorage = new CheckpointStorage(this.Monitor);
        this.integrations = new ModIntegrationManager(helper, this.OnQuickSaveSaved, this.OnQuickSaveLoaded);
        this.gmcmRegistrar = new GmcmRegistrar(helper, this.ModManifest, this.Translate);

        helper.Events.GameLoop.GameLaunched += this.OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += this.OnSaveLoaded;
        helper.Events.GameLoop.Saved += this.OnSaved;
        helper.Events.GameLoop.UpdateTicked += this.OnUpdateTicked;
        helper.Events.GameLoop.ReturnedToTitle += this.OnReturnedToTitle;
        helper.Events.Input.ButtonPressed += this.OnButtonPressed;
    }

    private string CurrentSaveFolder => this.checkpointStorage.GetCurrentSaveFolderName();

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        this.integrations.ResolveAll();
        this.gmcmRegistrar.Register(() => this.config, newConfig => this.config = newConfig);
        this.LogStartupDetails();
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        this.integrations.ResolveAll();

        if (this.autoQuickLoadInProgress)
        {
            this.CompleteAutoQuickLoad("SMAPI SaveLoaded");
            return;
        }

        this.ResetTransientState();

        if (!this.ShouldOfferAutoLoad())
            return;

        this.pendingAutoQuickLoad = true;
        this.Monitor.Log(
            $"[MSC-LOAD-001] Found live checkpoint marker. Next tick will call QuickSave.TryLoad. SaveFolder='{this.CurrentSaveFolder}'.",
            LogLevel.Info
        );
    }

    private void OnSaved(object? sender, SavedEventArgs e)
    {
        if (!this.config.EnableMod || !this.config.DeleteMarkerOnNormalSave)
            return;

        if (this.state != CheckpointWorkflowState.Idle || !this.checkpointStorage.HasLiveCheckpointMarker())
            return;

        if (DateTime.UtcNow <= this.suppressMarkerCleanupUntilUtc)
        {
            this.Monitor.Log("[MSC-SYNC-015] Ignoring Saved event marker cleanup because the live checkpoint was just created by this mod.", LogLevel.Trace);
            return;
        }

        this.checkpointStorage.DeleteLiveCheckpointMarker("a normal save completed");
        this.checkpointStorage.ResetSessionState();
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        this.checkpointStorage.ResetSessionState();
        this.ResetTransientState();
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (!this.config.EnableMod)
        {
            if (this.state != CheckpointWorkflowState.Idle || this.pendingAutoQuickLoad || this.autoQuickLoadInProgress)
            {
                this.Monitor.Log("[MSC-STATE-002] Active QuickSave checkpoint workflow canceled because the mod was disabled in config.", LogLevel.Warn);
                this.ResetTransientState();
            }

            return;
        }

        if (this.pendingAutoQuickLoad)
        {
            this.TryStartAutoQuickLoad();
            return;
        }

        this.MonitorAutoQuickLoad();
        this.MonitorPendingQuickSave();
    }

    private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
    {
        if (!Context.IsWorldReady || !this.config.SaveKey.JustPressed())
            return;

        if (!this.config.EnableMod)
        {
            this.Monitor.Log("[MSC-PRE-010] Live checkpoint hotkey ignored because the mod is disabled in config.", LogLevel.Trace);
            return;
        }

        this.Helper.Input.SuppressActiveKeybinds(this.config.SaveKey);

        if (!this.IsOutsideButtonCooldown())
            return;

        this.integrations.ResolveAll();

        if (!this.CanStartCheckpoint())
            return;

        this.lastButtonPressedUtc = DateTime.UtcNow;
        this.BeginCheckpoint();
    }

    private void OnQuickSaveSaved(object sender, ISavedEventArgs e)
    {
        if (this.state != CheckpointWorkflowState.WaitingForQuickSave)
            return;

        this.state = CheckpointWorkflowState.CreatingMultiSaveBackup;
        VanillaSaveBackup? syncBackup = null;

        try
        {
            this.Monitor.Log(
                "[MSC-SYNC-001] QuickSave finished. Validating and syncing fresh QuickSave files into the vanilla save slot, then calling Multi Save backup.",
                LogLevel.Info
            );

            if (!this.checkpointStorage.TrySyncQuickSaveIntoVanillaSlot(
                quickSaveStartedUtc: this.quickSaveStartedUtc,
                freshnessTolerance: this.config.QuickSaveFreshnessTolerance,
                copyRetryCount: this.config.SafeFileCopyRetryCount,
                copyRetryDelay: this.config.FileCopyRetryDelay,
                backup: out syncBackup,
                error: out string syncError))
            {
                this.Monitor.Log($"[MSC-SYNC-002] Checkpoint sync failed. {syncError}", LogLevel.Error);
                this.notifier.Warn("error.quicksave-sync-failed");
                return;
            }

            if (!this.TryCreateMultiSaveBackup())
            {
                this.HandleBackupFailureAfterSync(syncBackup, "backup hook was unavailable or returned false");
                return;
            }

            if (!this.checkpointStorage.TryMarkLiveCheckpointAvailable(out string markerError))
                this.Monitor.Log(markerError, LogLevel.Warn);
            else
                this.suppressMarkerCleanupUntilUtc = DateTime.UtcNow.AddSeconds(5);

            if (syncBackup is not null)
                this.checkpointStorage.DeleteSyncBackup(syncBackup);

            this.notifier.Show("message.created");
        }
        catch (TargetInvocationException ex)
        {
            Exception root = ex.InnerException ?? ex;
            this.HandleBackupFailureAfterSync(syncBackup, $"Multi Save backup hook threw. RootException: {root}");
        }
        catch (Exception ex)
        {
            this.HandleBackupFailureAfterSync(syncBackup, $"checkpoint bridge failed after QuickSave sync. Exception: {ex}");
        }
        finally
        {
            this.ResetTransientState();
        }
    }

    private void OnQuickSaveLoaded(object sender, ILoadedEventArgs e)
    {
        if (!this.autoQuickLoadInProgress)
            return;

        this.CompleteAutoQuickLoad("QuickSave LoadedEvent");
    }

    private void CompleteAutoQuickLoad(string confirmationSource)
    {
        this.autoQuickLoadInProgress = false;
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadStartedUtc = DateTime.MinValue;
        this.checkpointStorage.DeleteLiveCheckpointMarker($"live checkpoint restore was confirmed by {confirmationSource}");
        this.checkpointStorage.MarkLiveCheckpointConsumed(true);
        this.notifier.Show("message.live-loaded");
        this.Monitor.Log($"[MSC-LOAD-002] Live checkpoint restore confirmed by {confirmationSource}. Marker deleted; auto-load loop prevented.", LogLevel.Info);
    }

    private bool ShouldOfferAutoLoad()
    {
        return this.config.EnableMod
            && this.config.AutoLoadLiveCheckpoint
            && this.state == CheckpointWorkflowState.Idle
            && this.checkpointStorage.HasLiveCheckpointMarker()
            && !this.checkpointStorage.LiveMarkerConsumedThisSession;
    }

    private bool IsOutsideButtonCooldown()
    {
        return DateTime.UtcNow - this.lastButtonPressedUtc >= this.config.ButtonCooldown;
    }

    private void BeginCheckpoint()
    {
        this.state = CheckpointWorkflowState.WaitingForQuickSave;
        this.quickSaveStartedUtc = DateTime.UtcNow;
        this.quickSaveStoppedSavingUtc = null;

        this.locationGuard.StripKnownQuickSaveIncompatibleLocations();

        this.notifier.Show("message.saving");
        this.Monitor.Log(
            $"[MSC-QS-006] Checkpoint started. Waiting for QuickSave SavedEvent. SaveFolder='{this.CurrentSaveFolder}', QuickSaveStartedUtc='{this.quickSaveStartedUtc:O}'.",
            LogLevel.Info
        );

        if (!this.TryStartQuickSave())
            this.ResetTransientState();
    }

    private bool TryStartQuickSave()
    {
        try
        {
            bool started = this.integrations.QuickSaveApi!.TrySave(this.ModManifest);
            if (!started)
            {
                this.Monitor.Log(
                    $"[MSC-QS-005] QuickSave.TrySave returned false. SaveFolder='{this.CurrentSaveFolder}'. QuickSave refused to start.",
                    LogLevel.Warn
                );
                this.notifier.Warn("error.quicksave-blocked");
            }

            return started;
        }
        catch (Exception ex)
        {
            this.Monitor.Log(
                $"[MSC-QS-004] QuickSave.TrySave threw an exception(requester='{this.ModManifest.UniqueID}'). SaveFolder='{this.CurrentSaveFolder}'. Exception: {ex}",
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
            this.Monitor.Log(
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

            if (elapsedSinceStopped > this.config.QuickSaveEventGracePeriod)
            {
                this.Monitor.Log(
                    $"[MSC-QS-002] QuickSave stopped saving but no SavedEvent arrived in time. ElapsedSinceStoppedMs={(int)elapsedSinceStopped.TotalMilliseconds}, GraceMs={(int)this.config.QuickSaveEventGracePeriod.TotalMilliseconds}, SaveFolder='{this.CurrentSaveFolder}'.",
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

        if (elapsed > this.config.QuickSaveTimeout)
        {
            this.Monitor.Log(
                $"[MSC-QS-003] QuickSave timeout. ElapsedMs={(int)elapsed.TotalMilliseconds}, TimeoutMs={(int)this.config.QuickSaveTimeout.TotalMilliseconds}, SaveFolder='{this.CurrentSaveFolder}'. QuickSave started, but this mod never received SavedEvent.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.quicksave-failed");
            this.ResetTransientState();
        }
    }

    private void TryStartAutoQuickLoad()
    {
        if (!Context.IsWorldReady)
            return;

        this.integrations.ResolveAll();

        IQuickSaveApi? quickSaveApi = this.integrations.QuickSaveApi;
        if (quickSaveApi is null)
        {
            this.pendingAutoQuickLoad = false;
            this.Monitor.Log(
                $"[MSC-LOAD-003] Auto-load canceled. QuickSave API is missing. Expected mod id '{ModConstants.QuickSaveUniqueId}'. Marker was kept for a future retry.",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-missing");
            return;
        }

        if (quickSaveApi.IsSaving || quickSaveApi.IsLoading)
            return;

        this.pendingAutoQuickLoad = false;
        this.checkpointStorage.MarkLiveCheckpointConsumed(true);
        this.autoQuickLoadInProgress = true;
        this.autoQuickLoadStartedUtc = DateTime.UtcNow;

        try
        {
            if (!quickSaveApi.TryLoad(this.ModManifest))
            {
                this.autoQuickLoadInProgress = false;
                this.autoQuickLoadStartedUtc = DateTime.MinValue;
                this.checkpointStorage.MarkLiveCheckpointConsumed(false);
                this.Monitor.Log(
                    $"[MSC-LOAD-004] QuickSave.TryLoad returned false while starting live checkpoint restore. Marker was kept for a future retry. SaveFolder='{this.CurrentSaveFolder}'.",
                    LogLevel.Warn
                );
                this.notifier.Warn("error.live-load-blocked");
                return;
            }

            this.notifier.Show("message.live-loading");
            this.Monitor.Log("[MSC-LOAD-005] Triggered QuickSave load from the live checkpoint marker. Marker will be deleted when SaveLoaded or QuickSave LoadedEvent confirms success.", LogLevel.Info);
        }
        catch (Exception ex)
        {
            this.autoQuickLoadInProgress = false;
            this.autoQuickLoadStartedUtc = DateTime.MinValue;
            this.checkpointStorage.MarkLiveCheckpointConsumed(false);
            this.Monitor.Log(
                $"[MSC-LOAD-006] QuickSave.TryLoad threw an exception(requester='{this.ModManifest.UniqueID}'). Marker was kept for a future retry. SaveFolder='{this.CurrentSaveFolder}'. Exception: {ex}",
                LogLevel.Error
            );
            this.notifier.Warn("error.live-load-blocked");
        }
    }

    private void MonitorAutoQuickLoad()
    {
        if (!this.autoQuickLoadInProgress)
            return;

        TimeSpan elapsed = DateTime.UtcNow - this.autoQuickLoadStartedUtc;
        if (elapsed <= this.config.AutoLoadTimeout)
            return;

        this.autoQuickLoadInProgress = false;
        this.autoQuickLoadStartedUtc = DateTime.MinValue;
        this.checkpointStorage.MarkLiveCheckpointConsumed(false);
        this.Monitor.Log(
            $"[MSC-LOAD-007] Auto-load timed out while waiting for QuickSave LoadedEvent. ElapsedMs={(int)elapsed.TotalMilliseconds}, TimeoutMs={(int)this.config.AutoLoadTimeout.TotalMilliseconds}. Marker was kept for a future retry.",
            LogLevel.Warn
        );
        this.notifier.Warn("error.live-load-timeout");
    }

    private bool CanStartCheckpoint()
    {
        if (!this.config.EnableMod)
        {
            this.Monitor.Log("[MSC-PRE-000] Checkpoint start blocked because the mod is disabled in config.", LogLevel.Trace);
            return false;
        }

        if (this.config.BlockStandardEditionConflict && this.integrations.IsStandardEditionLoaded())
        {
            this.Monitor.Log(
                $"[MSC-PRE-006] Checkpoint start blocked because standard Multi Save Checkpoint is also installed. OtherModId='{ModConstants.StandardEditionUniqueId}'. Disable one edition to avoid duplicate checkpoint behavior.",
                LogLevel.Error
            );
            this.notifier.Warn("error.standard-edition-conflict");
            return false;
        }

        if (this.state != CheckpointWorkflowState.Idle)
        {
            this.Monitor.Log($"[MSC-PRE-002] Checkpoint start blocked. Current state is '{this.state}', expected '{CheckpointWorkflowState.Idle}'.", LogLevel.Warn);
            this.notifier.Warn("error.already-running");
            return false;
        }

        if (this.integrations.QuickSaveApi is null)
        {
            this.Monitor.Log(
                $"[MSC-PRE-003] Checkpoint start blocked. QuickSave API not found. Expected mod id '{ModConstants.QuickSaveUniqueId}'.",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-missing");
            return false;
        }

        if (this.integrations.MultiSaveBackupMethod is null)
        {
            this.Monitor.Log(
                $"[MSC-PRE-004] Checkpoint start blocked. Multi Save backup hook could not be resolved. Expected type '{ModConstants.MultiSaveTypeName}' and private static method 'SaveBackup'. LoadedModPresent={this.integrations.IsMultiSaveLoaded()}.",
                LogLevel.Error
            );
            this.notifier.Warn("error.multisave-hook-missing");
            return false;
        }

        if (this.integrations.QuickSaveApi.IsSaving || this.integrations.QuickSaveApi.IsLoading)
        {
            this.Monitor.Log(
                $"[MSC-PRE-005] Checkpoint start blocked. QuickSave is busy. IsSaving={this.integrations.QuickSaveApi.IsSaving}, IsLoading={this.integrations.QuickSaveApi.IsLoading}.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.quicksave-busy");
            return false;
        }

        if (this.locationGuard.IsCurrentLocationKnownIncompatible(out string locationReason))
        {
            this.Monitor.Log(
                $"[MSC-PRE-007] Checkpoint start blocked because the player is currently inside a known QuickSave-incompatible location. Reason='{locationReason}', Location='{Game1.currentLocation?.NameOrUniqueName}'.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.current-location-unsafe");
            return false;
        }

        return true;
    }

    private bool TryCreateMultiSaveBackup()
    {
        MethodInfo? backupMethod = this.integrations.MultiSaveBackupMethod;
        if (backupMethod is null)
        {
            this.Monitor.Log("[MSC-MS-003] Multi Save backup failed. Backup hook was null at invocation time.", LogLevel.Error);
            return false;
        }

        this.Monitor.Log(
            $"[MSC-MS-004] Invoking Multi Save backup hook. DeclaringType='{backupMethod.DeclaringType?.FullName}', Method='{backupMethod.Name}'.",
            LogLevel.Trace
        );

        backupMethod.Invoke(obj: null, parameters: Array.Empty<object>());
        return true;
    }

    private void HandleBackupFailureAfterSync(VanillaSaveBackup? syncBackup, string reason)
    {
        this.Monitor.Log($"[MSC-MS-006] Multi Save backup failed after QuickSave sync. SaveFolder='{this.CurrentSaveFolder}'. Reason: {reason}", LogLevel.Error);

        if (syncBackup is not null && this.config.RestoreVanillaFilesIfBackupFails)
        {
            if (!this.checkpointStorage.TryRollbackVanillaSlot(syncBackup, this.config.SafeFileCopyRetryCount, this.config.FileCopyRetryDelay, out string rollbackError))
                this.Monitor.Log(rollbackError, LogLevel.Error);
        }

        this.notifier.Warn("error.multisave-backup");
    }

    private void ResetTransientState()
    {
        this.state = CheckpointWorkflowState.Idle;
        this.quickSaveStartedUtc = DateTime.MinValue;
        this.quickSaveStoppedSavingUtc = null;
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadInProgress = false;
        this.autoQuickLoadStartedUtc = DateTime.MinValue;
        this.locationGuard.RestoreStrippedLocations();
    }

    private void LogStartupDetails()
    {
        this.Monitor.Log($"[MSC-INIT-001] {this.ModManifest.Name} {this.ModManifest.Version} loaded.", LogLevel.Info);
        this.Monitor.Log($"[MSC-INIT-002] GMCM detected: {this.integrations.IsGmcmLoaded()}", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-003] QuickSave detected: {this.integrations.IsQuickSaveLoaded()} (mod id: {ModConstants.QuickSaveUniqueId})", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-004] Multi Save - Continued detected: {this.integrations.IsMultiSaveLoaded()} (mod id: {ModConstants.MultiSaveUniqueId})", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-005] Multi Save backup hook resolved: {this.integrations.MultiSaveBackupMethod is not null}", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-006] Current save folder: '{this.CurrentSaveFolder}'", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-007] Live checkpoint marker present: {this.checkpointStorage.HasLiveCheckpointMarker()}", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-008] Config: Enabled={this.config.EnableMod}, AutoLoadLiveCheckpoint={this.config.AutoLoadLiveCheckpoint}, DeleteMarkerOnNormalSave={this.config.DeleteMarkerOnNormalSave}, BlockStandardEditionConflict={this.config.BlockStandardEditionConflict}, QuickSaveTimeoutMs={(int)this.config.QuickSaveTimeout.TotalMilliseconds}, QuickSaveEventGraceMs={(int)this.config.QuickSaveEventGracePeriod.TotalMilliseconds}, AutoLoadTimeoutMs={(int)this.config.AutoLoadTimeout.TotalMilliseconds}, FreshnessToleranceMs={(int)this.config.QuickSaveFreshnessTolerance.TotalMilliseconds}, CopyRetries={this.config.SafeFileCopyRetryCount}.", LogLevel.Trace);

        if (this.config.BlockStandardEditionConflict && this.integrations.IsStandardEditionLoaded())
        {
            this.Monitor.Log(
                $"[MSC-INIT-009] Standard Multi Save Checkpoint is also installed. Hotkey will be blocked unless BlockStandardEditionConflict is disabled. OtherModId='{ModConstants.StandardEditionUniqueId}'.",
                LogLevel.Warn
            );
        }
    }

    private string Translate(string key)
    {
        return this.Helper.Translation.Get(key);
    }
}
