using MultiSaveCheckpointQuickSaveEdition.Infrastructure;
using MultiSaveCheckpointQuickSaveEdition.Services;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace MultiSaveCheckpointQuickSaveEdition;

public sealed class ModEntry : Mod
{
    private ModConfig config = null!;
    private PlayerNotifier notifier = null!;
    private CheckpointStorage checkpointStorage = null!;
    private LocationCompatibilityGuard locationGuard = null!;
    private ModIntegrationManager integrations = null!;
    private GmcmRegistrar gmcmRegistrar = null!;
    private AutoLoadWorkflow autoLoadWorkflow = null!;
    private QuickSaveCheckpointWorkflow checkpointWorkflow = null!;

    public override void Entry(IModHelper helper)
    {
        this.config = helper.ReadConfig<ModConfig>();

        this.notifier = new PlayerNotifier(
            shouldShowHudMessages: () => this.config.ShowHudMessages,
            translate: this.Translate
        );

        this.checkpointStorage = new CheckpointStorage(this.Monitor);
        this.locationGuard = new LocationCompatibilityGuard(this.Monitor, translationKey => this.notifier.Show(translationKey));
        this.integrations = new ModIntegrationManager(helper, this.OnQuickSaveSaved, this.OnQuickSaveLoaded);
        this.gmcmRegistrar = new GmcmRegistrar(helper, this.ModManifest, this.Translate);

        this.autoLoadWorkflow = new AutoLoadWorkflow(
            monitor: this.Monitor,
            manifest: this.ModManifest,
            getConfig: () => this.config,
            storage: this.checkpointStorage,
            integrations: this.integrations,
            notifier: this.notifier
        );

        this.checkpointWorkflow = new QuickSaveCheckpointWorkflow(
            monitor: this.Monitor,
            manifest: this.ModManifest,
            getConfig: () => this.config,
            notifier: this.notifier,
            locationGuard: this.locationGuard,
            storage: this.checkpointStorage,
            integrations: this.integrations,
            autoLoadWorkflow: this.autoLoadWorkflow
        );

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

        if (this.autoLoadWorkflow.HandleSaveLoaded())
        {
            this.checkpointWorkflow.ResetTransientState();
            this.checkpointWorkflow.ResetAutomaticBackupTimer();
            return;
        }

        this.checkpointWorkflow.CancelActiveWorkflow("a save was loaded outside the live checkpoint restore flow");
        this.checkpointWorkflow.ResetAutomaticBackupTimer();
        this.autoLoadWorkflow.ScheduleIfNeeded();
    }

    private void OnSaved(object? sender, SavedEventArgs e)
    {
        this.autoLoadWorkflow.HandleNormalSaveCompleted(this.checkpointWorkflow.IsIdle);
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        this.checkpointStorage.ResetSessionState();
        this.checkpointWorkflow.CancelActiveWorkflow("the player returned to title");
        this.autoLoadWorkflow.ResetTransientState();
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (!this.config.EnableMod)
        {
            this.checkpointWorkflow.Update();
            this.autoLoadWorkflow.Update();
            return;
        }

        this.autoLoadWorkflow.Update();
        this.checkpointWorkflow.Update();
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
        this.checkpointWorkflow.TryStart();
    }

    private void OnQuickSaveSaved(object sender, ISavedEventArgs e)
    {
        this.checkpointWorkflow.OnQuickSaveSaved();
    }

    private void OnQuickSaveLoaded(object sender, ILoadedEventArgs e)
    {
        this.autoLoadWorkflow.OnQuickSaveLoaded();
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
        this.Monitor.Log($"[MSC-INIT-008] Config: Enabled={this.config.EnableMod}, AutoBackups={this.config.EnableAutomaticBackups}, AutoBackupIntervalMinutes={this.config.AutomaticBackupIntervalMinutes}, AutoLoadLiveCheckpoint={this.config.AutoLoadLiveCheckpoint}, DeleteMarkerOnNormalSave={this.config.DeleteMarkerOnNormalSave}, BlockStandardEditionConflict={this.config.BlockStandardEditionConflict}, RestoreVanillaFilesIfBackupFails={this.config.RestoreVanillaFilesIfBackupFails}, QuickSaveTimeoutMs={(int)this.config.QuickSaveTimeout.TotalMilliseconds}, QuickSaveEventGraceMs={(int)this.config.QuickSaveEventGracePeriod.TotalMilliseconds}, AutoLoadTimeoutMs={(int)this.config.AutoLoadTimeout.TotalMilliseconds}, FreshnessToleranceMs={(int)this.config.QuickSaveFreshnessTolerance.TotalMilliseconds}, CopyRetries={this.config.SafeFileCopyRetryCount}, CopyRetryDelayMs={(int)this.config.FileCopyRetryDelay.TotalMilliseconds}.", LogLevel.Trace);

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
