using System;
using System.Reflection;
using MultiSaveCheckpoint.Infrastructure;
using MultiSaveCheckpoint.Models;
using MultiSaveCheckpoint.Services;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace MultiSaveCheckpoint;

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
            translationKey => this.notifier.Show(translationKey)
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

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        this.integrations.ResolveAll();
        this.gmcmRegistrar.Register(() => this.config, newConfig => this.config = newConfig);
        this.LogStartupDetails();
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        this.integrations.ResolveAll();
        this.ResetTransientState();

        bool shouldOfferAutoLoad =
            this.state == CheckpointWorkflowState.Idle &&
            this.checkpointStorage.HasLiveCheckpointMarker() &&
            !this.checkpointStorage.LiveMarkerConsumedThisSession;

        if (!shouldOfferAutoLoad)
            return;

        this.pendingAutoQuickLoad = true;
        this.Monitor.Log(
            $"[MSC-LOAD-001] Found live checkpoint marker. Next tick will call QuickSave.TryLoad. SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'.",
            LogLevel.Info
        );
    }

    private void OnSaved(object? sender, SavedEventArgs e)
    {
        if (this.state != CheckpointWorkflowState.Idle || !this.checkpointStorage.HasLiveCheckpointMarker())
            return;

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
        if (this.pendingAutoQuickLoad)
        {
            this.TryStartAutoQuickLoad();
            return;
        }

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

        TimeSpan elapsed = DateTime.UtcNow - this.quickSaveStartedUtc;

        if (!quickSaveApi.IsSaving && elapsed > ModConstants.QuickSaveFailureGracePeriod)
        {
            this.Monitor.Log(
                $"[MSC-QS-002] QuickSave stopped before the SavedEvent reached MultiSaveCheckpoint. " +
                $"ElapsedMs={(int)elapsed.TotalMilliseconds}, GraceMs={(int)ModConstants.QuickSaveFailureGracePeriod.TotalMilliseconds}, SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. " +
                "Common causes: QuickSave aborted, another mod interrupted saving, or the event never fired.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.quicksave-failed");
            this.ResetTransientState();
            return;
        }

        if (elapsed > ModConstants.QuickSaveFailureTimeout)
        {
            this.Monitor.Log(
                $"[MSC-QS-003] QuickSave timeout. " +
                $"ElapsedMs={(int)elapsed.TotalMilliseconds}, TimeoutMs={(int)ModConstants.QuickSaveFailureTimeout.TotalMilliseconds}, SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. " +
                "QuickSave started, but this mod never received SavedEvent.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.quicksave-failed");
            this.ResetTransientState();
        }
    }

    private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
    {
        if (!Context.IsWorldReady || !this.config.SaveKey.JustPressed())
            return;

        this.Helper.Input.SuppressActiveKeybinds(this.config.SaveKey);

        if (DateTime.UtcNow - this.lastButtonPressedUtc < ModConstants.ButtonCooldown)
            return;

        this.lastButtonPressedUtc = DateTime.UtcNow;

        if (!Context.IsMainPlayer)
        {
            this.Monitor.Log("[MSC-PRE-001] Checkpoint start blocked. In multiplayer, only the host/main player can create a live checkpoint.", LogLevel.Warn);
            this.notifier.Warn("error.host-only");
            return;
        }

        this.integrations.ResolveAll();

        if (!this.CanStartCheckpoint())
            return;

        this.locationGuard.StripKnownQuickSaveIncompatibleLocations();

        bool started;
        try
        {
            started = this.integrations.QuickSaveApi!.TrySave(this.ModManifest);
        }
        catch (Exception ex)
        {
            this.Monitor.Log(
                $"[MSC-QS-004] QuickSave.TrySave threw an exception(requester='{this.ModManifest.UniqueID}'). SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. Exception: {ex}",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-blocked");
            this.ResetTransientState();
            return;
        }

        if (!started)
        {
            this.Monitor.Log(
                $"[MSC-QS-005] QuickSave.TrySave returned false. SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. " +
                "QuickSave refused to start. Common causes: menu open, cutscene or festival, sleeping, saving blocked by the current state, or another mod denied the save.",
                LogLevel.Warn
            );
            this.notifier.Warn("error.quicksave-blocked");
            this.ResetTransientState();
            return;
        }

        this.state = CheckpointWorkflowState.WaitingForQuickSave;
        this.quickSaveStartedUtc = DateTime.UtcNow;
        this.notifier.Show("message.saving");
        this.Monitor.Log(
            $"[MSC-QS-006] Checkpoint started. Waiting for QuickSave SavedEvent. SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'.",
            LogLevel.Info
        );
    }

    private void OnQuickSaveSaved(object sender, ISavedEventArgs e)
    {
        if (this.state != CheckpointWorkflowState.WaitingForQuickSave)
            return;

        this.state = CheckpointWorkflowState.CreatingMultiSaveBackup;

        try
        {
            this.Monitor.Log(
                "[MSC-SYNC-001] QuickSave finished. Syncing QuickSave files into the vanilla save slot, then calling Multi Save backup.",
                LogLevel.Info
            );

            if (!this.checkpointStorage.TrySyncQuickSaveIntoVanillaSlot(out string syncError))
            {
                this.Monitor.Log($"[MSC-SYNC-002] Checkpoint sync failed. {syncError}", LogLevel.Error);
                this.notifier.Warn("error.quicksave-sync-failed");
                return;
            }

            if (!this.TryCreateMultiSaveBackup())
            {
                this.notifier.Warn("error.multisave-backup");
                return;
            }

            this.notifier.Show("message.created");
        }
        catch (TargetInvocationException ex)
        {
            Exception root = ex.InnerException ?? ex;
            this.Monitor.Log(
                $"[MSC-MS-001] Multi Save backup threw after QuickSave sync. SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. RootException: {root}",
                LogLevel.Error
            );
            this.notifier.Warn("error.multisave-backup");
        }
        catch (Exception ex)
        {
            this.Monitor.Log(
                $"[MSC-MS-002] Checkpoint bridge failed after QuickSave sync. SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. Exception: {ex}",
                LogLevel.Error
            );
            this.notifier.Warn("error.multisave-backup");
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

        this.autoQuickLoadInProgress = false;
        this.pendingAutoQuickLoad = false;
        this.notifier.Show("message.live-loaded");
        this.Monitor.Log("[MSC-LOAD-002] QuickSave finished loading the live checkpoint.", LogLevel.Info);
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
                $"[MSC-LOAD-003] Auto-load canceled. QuickSave API is missing. Expected mod id '{ModConstants.QuickSaveUniqueId}'.",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-missing");
            return;
        }

        if (quickSaveApi.IsSaving || quickSaveApi.IsLoading)
            return;

        this.pendingAutoQuickLoad = false;

        try
        {
            this.checkpointStorage.MarkLiveCheckpointConsumed(true);
            this.checkpointStorage.DeleteLiveCheckpointMarker("the live checkpoint auto-load is starting");

            if (!quickSaveApi.TryLoad(this.ModManifest))
            {
                this.checkpointStorage.MarkLiveCheckpointConsumed(false);
                this.Monitor.Log(
                    $"[MSC-LOAD-004] QuickSave.TryLoad returned false while starting live checkpoint restore. QuickSave refused to load the temporary checkpoint. SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'.",
                    LogLevel.Warn
                );
                this.notifier.Warn("error.live-load-blocked");
                return;
            }

            this.autoQuickLoadInProgress = true;
            this.notifier.Show("message.live-loading");
            this.Monitor.Log("[MSC-LOAD-005] Triggered QuickSave load from the live checkpoint marker to restore position and time.", LogLevel.Info);
        }
        catch (Exception ex)
        {
            this.autoQuickLoadInProgress = false;
            this.checkpointStorage.MarkLiveCheckpointConsumed(false);
            this.Monitor.Log(
                $"[MSC-LOAD-006] QuickSave.TryLoad threw an exception(requester='{this.ModManifest.UniqueID}'). SaveFolder='{this.checkpointStorage.GetCurrentSaveFolderName()}'. Exception: {ex}",
                LogLevel.Error
            );
            this.notifier.Warn("error.live-load-blocked");
        }
    }

    private bool CanStartCheckpoint()
    {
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

    private void ResetTransientState()
    {
        this.state = CheckpointWorkflowState.Idle;
        this.quickSaveStartedUtc = DateTime.MinValue;
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadInProgress = false;
        this.locationGuard.RestoreStrippedLocations();
    }

    private void LogStartupDetails()
    {
        this.Monitor.Log($"[MSC-INIT-001] {this.ModManifest.Name} {this.ModManifest.Version} loaded.", LogLevel.Info);
        this.Monitor.Log($"[MSC-INIT-002] GMCM detected: {this.integrations.IsGmcmLoaded()}", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-003] QuickSave detected: {this.integrations.IsQuickSaveLoaded()} (mod id: {ModConstants.QuickSaveUniqueId})", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-004] Multi Save - Continued detected: {this.integrations.IsMultiSaveLoaded()} (mod id: {ModConstants.MultiSaveUniqueId})", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-005] Multi Save backup hook resolved: {this.integrations.MultiSaveBackupMethod is not null}", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-006] Current save folder: '{this.checkpointStorage.GetCurrentSaveFolderName()}'", LogLevel.Trace);
        this.Monitor.Log($"[MSC-INIT-007] Live checkpoint marker present: {this.checkpointStorage.HasLiveCheckpointMarker()}", LogLevel.Trace);
    }

    private string Translate(string key)
    {
        return this.Helper.Translation.Get(key);
    }
}
