using MultiSaveCheckpointQuickSaveEdition.Infrastructure;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpointQuickSaveEdition.Services;

internal sealed class AutoLoadWorkflow
{
    private readonly IMonitor monitor;
    private readonly IManifest manifest;
    private readonly Func<ModConfig> getConfig;
    private readonly CheckpointStorage storage;
    private readonly ModIntegrationManager integrations;
    private readonly PlayerNotifier notifier;

    private DateTime autoQuickLoadStartedUtc = DateTime.MinValue;
    private DateTime normalSaveCleanupSuppressUntilUtc = DateTime.MinValue;
    private int normalSaveCleanupSuppressionsRemaining;
    private bool pendingAutoQuickLoad;
    private bool autoQuickLoadInProgress;

    public AutoLoadWorkflow(
        IMonitor monitor,
        IManifest manifest,
        Func<ModConfig> getConfig,
        CheckpointStorage storage,
        ModIntegrationManager integrations,
        PlayerNotifier notifier)
    {
        this.monitor = monitor;
        this.manifest = manifest;
        this.getConfig = getConfig;
        this.storage = storage;
        this.integrations = integrations;
        this.notifier = notifier;
    }

    public bool IsActive => this.pendingAutoQuickLoad || this.autoQuickLoadInProgress;

    public bool HandleSaveLoaded()
    {
        if (!this.autoQuickLoadInProgress)
            return false;

        this.CompleteAutoQuickLoad("SMAPI SaveLoaded");
        return true;
    }

    public void ScheduleIfNeeded()
    {
        if (!this.ShouldOfferAutoLoad())
            return;

        this.pendingAutoQuickLoad = true;
        this.monitor.Log(
            $"[MSC-LOAD-001] Found live checkpoint marker. Next tick will call QuickSave.TryLoad. SaveFolder='{this.storage.GetCurrentSaveFolderName()}'.",
            LogLevel.Info
        );
    }

    public void Update()
    {
        if (!this.getConfig().EnableMod)
        {
            if (this.IsActive)
                this.Cancel("mod was disabled in config");

            return;
        }

        if (this.pendingAutoQuickLoad)
        {
            this.TryStartAutoQuickLoad();
            return;
        }

        this.MonitorAutoQuickLoad();
    }

    public void OnQuickSaveLoaded()
    {
        if (!this.autoQuickLoadInProgress)
            return;

        this.CompleteAutoQuickLoad("QuickSave LoadedEvent");
    }

    public void HandleNormalSaveCompleted(bool checkpointWorkflowIsIdle)
    {
        ModConfig config = this.getConfig();
        if (!config.EnableMod || !config.DeleteMarkerOnNormalSave || !checkpointWorkflowIsIdle)
            return;

        if (!this.storage.HasLiveCheckpointMarker())
            return;

        if (this.normalSaveCleanupSuppressionsRemaining > 0 && DateTime.UtcNow <= this.normalSaveCleanupSuppressUntilUtc)
        {
            this.normalSaveCleanupSuppressionsRemaining--;
            this.monitor.Log(
                $"[MSC-SYNC-015] Ignoring one Saved event marker cleanup because the live checkpoint was just created by this mod. SuppressionsRemaining={this.normalSaveCleanupSuppressionsRemaining}.",
                LogLevel.Trace
            );
            return;
        }

        if (this.normalSaveCleanupSuppressionsRemaining > 0)
            this.normalSaveCleanupSuppressionsRemaining = 0;

        this.storage.DeleteLiveCheckpointMarker("a normal save completed");
        this.storage.ResetSessionState();
    }

    public void SuppressNextNormalSaveCleanup(TimeSpan maxDuration)
    {
        this.normalSaveCleanupSuppressionsRemaining++;
        this.normalSaveCleanupSuppressUntilUtc = DateTime.UtcNow + maxDuration;
    }

    public void ResetTransientState()
    {
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadInProgress = false;
        this.autoQuickLoadStartedUtc = DateTime.MinValue;
    }

    public void Cancel(string reason)
    {
        if (this.IsActive)
            this.monitor.Log($"[MSC-LOAD-008] Auto-load workflow canceled because {reason}. Marker was kept for a future retry.", LogLevel.Warn);

        this.ResetTransientState();
        this.storage.MarkLiveCheckpointConsumed(false);
    }

    private bool ShouldOfferAutoLoad()
    {
        ModConfig config = this.getConfig();
        return config.EnableMod
            && config.AutoLoadLiveCheckpoint
            && this.storage.HasLiveCheckpointMarker()
            && !this.storage.LiveMarkerConsumedThisSession;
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
            this.monitor.Log(
                $"[MSC-LOAD-003] Auto-load canceled. QuickSave API is missing. Expected mod id '{ModConstants.QuickSaveUniqueId}'. Marker was kept for a future retry.",
                LogLevel.Error
            );
            this.notifier.Warn("error.quicksave-missing");
            return;
        }

        if (quickSaveApi.IsSaving || quickSaveApi.IsLoading)
            return;

        this.pendingAutoQuickLoad = false;
        this.storage.MarkLiveCheckpointConsumed(true);
        this.autoQuickLoadInProgress = true;
        this.autoQuickLoadStartedUtc = DateTime.UtcNow;

        try
        {
            if (!quickSaveApi.TryLoad(this.manifest))
            {
                this.autoQuickLoadInProgress = false;
                this.autoQuickLoadStartedUtc = DateTime.MinValue;
                this.storage.MarkLiveCheckpointConsumed(false);
                this.monitor.Log(
                    $"[MSC-LOAD-004] QuickSave.TryLoad returned false while starting live checkpoint restore. Marker was kept for a future retry. SaveFolder='{this.storage.GetCurrentSaveFolderName()}'.",
                    LogLevel.Warn
                );
                this.notifier.Warn("error.live-load-blocked");
                return;
            }

            this.notifier.Show("message.live-loading");
            this.monitor.Log("[MSC-LOAD-005] Triggered QuickSave load from the live checkpoint marker. Marker will be deleted when SaveLoaded or QuickSave LoadedEvent confirms success.", LogLevel.Info);
        }
        catch (Exception ex)
        {
            this.autoQuickLoadInProgress = false;
            this.autoQuickLoadStartedUtc = DateTime.MinValue;
            this.storage.MarkLiveCheckpointConsumed(false);
            this.monitor.Log(
                $"[MSC-LOAD-006] QuickSave.TryLoad threw an exception(requester='{this.manifest.UniqueID}'). Marker was kept for a future retry. SaveFolder='{this.storage.GetCurrentSaveFolderName()}'. Exception: {ex}",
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
        TimeSpan timeout = this.getConfig().AutoLoadTimeout;
        if (elapsed <= timeout)
            return;

        this.autoQuickLoadInProgress = false;
        this.autoQuickLoadStartedUtc = DateTime.MinValue;
        this.storage.MarkLiveCheckpointConsumed(false);
        this.monitor.Log(
            $"[MSC-LOAD-007] Auto-load timed out while waiting for QuickSave LoadedEvent. ElapsedMs={(int)elapsed.TotalMilliseconds}, TimeoutMs={(int)timeout.TotalMilliseconds}. Marker was kept for a future retry.",
            LogLevel.Warn
        );
        this.notifier.Warn("error.live-load-timeout");
    }

    private void CompleteAutoQuickLoad(string confirmationSource)
    {
        this.autoQuickLoadInProgress = false;
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadStartedUtc = DateTime.MinValue;
        this.storage.DeleteLiveCheckpointMarker($"live checkpoint restore was confirmed by {confirmationSource}");
        this.storage.MarkLiveCheckpointConsumed(true);
        this.notifier.Show("message.live-loaded");
        this.monitor.Log($"[MSC-LOAD-002] Live checkpoint restore confirmed by {confirmationSource}. Marker deleted; auto-load loop prevented.", LogLevel.Info);
    }
}
