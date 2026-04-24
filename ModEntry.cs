using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace MultiSaveCheckpoint;

public sealed class ModEntry : Mod
{
    private const string MultiSaveUniqueId = "recon88.MultiSave";
    private const string MultiSaveTypeName = "MultiSave.ModEntry";
    private const string QuickSaveUniqueId = "DLX.QuickSave";
    private const string GmcmUniqueId = "spacechase0.GenericModConfigMenu";

    private static readonly TimeSpan ButtonCooldown = TimeSpan.FromSeconds(0.75);
    private static readonly TimeSpan QuickSaveFailureTimeout = TimeSpan.FromSeconds(12);

    private const string QuickSaveFileName = "Quicksave";
    private const string QuickSaveInfoFileName = "Quicksave_SaveGameInfo";
    private const string VanillaSaveInfoFileName = "SaveGameInfo";
    private const string LiveCheckpointMarkerFileName = "CheckpointBridge_Live.marker";
    private const string DeepWoodsMaxHouseTypeName = "DeepWoodsMod.DeepWoodsMaxHouse";
    private const string EastScarpValkyrieWarpRoomName = "EastScarp_ValkyrieWarpRoom";

    private enum SaveState
    {
        Idle,
        WaitingForQuickSave,
        CreatingMultiSaveBackup
    }

    private sealed class RemovedLocationEntry
    {
        public GameLocation Location { get; }
        public int Index { get; }

        public RemovedLocationEntry(GameLocation location, int index)
        {
            this.Location = location;
            this.Index = index;
        }
    }

    private ModConfig config = null!;
    private IQuickSaveApi? quickSaveApi;
    private MethodInfo? multiSaveBackupMethod;
    private SaveState state = SaveState.Idle;
    private DateTime lastButtonPressedUtc = DateTime.MinValue;
    private DateTime quickSaveStartedUtc = DateTime.MinValue;

    private bool pendingAutoQuickLoad;
    private bool autoQuickLoadInProgress;
    private bool liveMarkerConsumedThisSession;

    private readonly List<RemovedLocationEntry> strippedLocations = new();

    public override void Entry(IModHelper helper)
    {
        this.config = helper.ReadConfig<ModConfig>();

        helper.Events.GameLoop.GameLaunched += this.OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += this.OnSaveLoaded;
        helper.Events.GameLoop.Saved += this.OnSaved;
        helper.Events.GameLoop.UpdateTicked += this.OnUpdateTicked;
        helper.Events.GameLoop.ReturnedToTitle += this.OnReturnedToTitle;
        helper.Events.Input.ButtonPressed += this.OnButtonPressed;
    }

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        this.ResolveIntegrations();
        this.RegisterWithGmcm();
        this.LogStartupDetails();
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        this.ResolveIntegrations();
        this.ResetTransientState();

        if (this.state == SaveState.Idle && this.HasLiveCheckpointMarker() && !this.liveMarkerConsumedThisSession)
        {
            this.pendingAutoQuickLoad = true;
            this.Monitor.Log("Detected live checkpoint marker in the save folder. Will trigger QuickSave load on the next update tick.", LogLevel.Info);
        }
    }

    private void OnSaved(object? sender, SavedEventArgs e)
    {
        if (this.state == SaveState.Idle && this.HasLiveCheckpointMarker())
        {
            this.TryDeleteLiveCheckpointMarker("a normal save completed");
            this.liveMarkerConsumedThisSession = false;
        }
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        this.liveMarkerConsumedThisSession = false;
        this.ResetTransientState();
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (this.pendingAutoQuickLoad)
        {
            this.TryStartAutoQuickLoad();
            return;
        }

        if (this.state != SaveState.WaitingForQuickSave)
            return;

        if (this.quickSaveApi is null)
        {
            this.WarnPlayer("error.quicksave-missing");
            this.ResetTransientState();
            return;
        }

        if (!this.quickSaveApi.IsSaving && DateTime.UtcNow - this.quickSaveStartedUtc > TimeSpan.FromSeconds(1.0))
        {
            this.Monitor.Log("QuickSave stopped saving before the bridge received a SavedEvent. Restoring stripped locations and resetting state.", LogLevel.Warn);
            this.WarnPlayer("error.quicksave-failed");
            this.ResetTransientState();
            return;
        }

        if (DateTime.UtcNow - this.quickSaveStartedUtc > QuickSaveFailureTimeout)
        {
            this.Monitor.Log("QuickSave did not finish within the timeout window. Restoring stripped locations and resetting state.", LogLevel.Warn);
            this.WarnPlayer("error.quicksave-failed");
            this.ResetTransientState();
        }
    }

    private void TryStartAutoQuickLoad()
    {
        if (!Context.IsWorldReady)
            return;

        this.ResolveIntegrations();

        if (this.quickSaveApi is null)
        {
            this.pendingAutoQuickLoad = false;
            this.WarnPlayer("error.quicksave-missing");
            return;
        }

        if (this.quickSaveApi.IsSaving || this.quickSaveApi.IsLoading)
            return;

        this.pendingAutoQuickLoad = false;

        try
        {
            this.liveMarkerConsumedThisSession = true;
            this.TryDeleteLiveCheckpointMarker("the live checkpoint auto-load is starting");

            if (!this.quickSaveApi.TryLoad(this.ModManifest))
            {
                this.liveMarkerConsumedThisSession = false;
                this.WarnPlayer("error.live-load-blocked");
                return;
            }

            this.autoQuickLoadInProgress = true;
            this.ShowPlayer("message.live-loading");
            this.Monitor.Log("Triggered QuickSave load from the live checkpoint marker to restore exact position and time.", LogLevel.Info);
        }
        catch (Exception ex)
        {
            this.autoQuickLoadInProgress = false;
            this.liveMarkerConsumedThisSession = false;
            this.Monitor.Log($"Failed to trigger QuickSave live checkpoint load: {ex}", LogLevel.Error);
            this.WarnPlayer("error.live-load-blocked");
        }
    }

    private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
    {
        if (!Context.IsWorldReady || !this.config.SaveKey.JustPressed())
            return;

        this.Helper.Input.SuppressActiveKeybinds(this.config.SaveKey);

        if (DateTime.UtcNow - this.lastButtonPressedUtc < ButtonCooldown)
            return;

        this.lastButtonPressedUtc = DateTime.UtcNow;

        if (!Context.IsMainPlayer)
        {
            this.WarnPlayer("error.host-only");
            return;
        }

        this.ResolveIntegrations();

        if (this.state != SaveState.Idle)
        {
            this.WarnPlayer("error.already-running");
            return;
        }

        if (this.quickSaveApi is null)
        {
            this.WarnPlayer("error.quicksave-missing");
            return;
        }

        if (this.multiSaveBackupMethod is null)
        {
            this.WarnPlayer("error.multisave-hook-missing");
            return;
        }

        if (this.quickSaveApi.IsSaving || this.quickSaveApi.IsLoading)
        {
            this.WarnPlayer("error.quicksave-busy");
            return;
        }

        this.StripKnownQuickSaveIncompatibleLocations();

        bool started;
        try
        {
            started = this.quickSaveApi.TrySave(this.ModManifest);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Failed to trigger QuickSave API: {ex}", LogLevel.Error);
            this.WarnPlayer("error.quicksave-blocked");
            this.ResetTransientState();
            return;
        }

        if (!started)
        {
            this.WarnPlayer("error.quicksave-blocked");
            this.ResetTransientState();
            return;
        }

        this.state = SaveState.WaitingForQuickSave;
        this.quickSaveStartedUtc = DateTime.UtcNow;
        this.ShowPlayer("message.saving");
        this.Monitor.Log("Triggered QuickSave API for checkpoint bridge save.", LogLevel.Info);
    }

    private void OnQuickSaveSaved(object sender, ISavedEventArgs e)
    {
        if (this.state != SaveState.WaitingForQuickSave)
            return;

        this.state = SaveState.CreatingMultiSaveBackup;

        try
        {
            this.Monitor.Log("QuickSave finished. Syncing QuickSave files into the vanilla save slot before creating a Multi Save checkpoint backup.", LogLevel.Info);

            if (!this.TrySyncQuickSaveIntoVanillaSlot())
            {
                this.WarnPlayer("error.quicksave-sync-failed");
                return;
            }

            if (!this.TryCreateMultiSaveBackup())
            {
                this.WarnPlayer("error.multisave-backup");
                return;
            }

            this.ShowPlayer("message.created");
        }
        catch (TargetInvocationException ex)
        {
            Exception root = ex.InnerException ?? ex;
            this.Monitor.Log($"Checkpoint bridge failed after QuickSave: {root}", LogLevel.Error);
            this.WarnPlayer("error.multisave-backup");
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Checkpoint bridge failed after QuickSave: {ex}", LogLevel.Error);
            this.WarnPlayer("error.multisave-backup");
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
        this.ShowPlayer("message.live-loaded");
        this.Monitor.Log("QuickSave live checkpoint load completed.", LogLevel.Info);
    }

    private void ResolveIntegrations()
    {
        this.ResolveQuickSaveApi();
        this.ResolveMultiSaveBackupHook();
    }

    private void ResolveQuickSaveApi()
    {
        IQuickSaveApi? newApi = this.Helper.ModRegistry.GetApi<IQuickSaveApi>(QuickSaveUniqueId);
        if (ReferenceEquals(newApi, this.quickSaveApi))
            return;

        if (this.quickSaveApi is not null)
        {
            this.quickSaveApi.SavedEvent -= this.OnQuickSaveSaved;
            this.quickSaveApi.LoadedEvent -= this.OnQuickSaveLoaded;
        }

        this.quickSaveApi = newApi;

        if (this.quickSaveApi is not null)
        {
            this.quickSaveApi.SavedEvent += this.OnQuickSaveSaved;
            this.quickSaveApi.LoadedEvent += this.OnQuickSaveLoaded;
        }
    }

    private void ResolveMultiSaveBackupHook()
    {
        Type? multiSaveType = AppDomain.CurrentDomain
            .GetAssemblies()
            .Select(assembly => assembly.GetType(MultiSaveTypeName, throwOnError: false))
            .FirstOrDefault(type => type is not null);

        this.multiSaveBackupMethod = multiSaveType?.GetMethod("SaveBackup", BindingFlags.NonPublic | BindingFlags.Static);
    }

    private void StripKnownQuickSaveIncompatibleLocations()
    {
        this.RestoreStrippedLocations();

        List<string> strippedReasons = new();

        for (int i = Game1.locations.Count - 1; i >= 0; i--)
        {
            GameLocation location = Game1.locations[i];
            string? fullName = location.GetType().FullName;
            string nameOrUnique = location.NameOrUniqueName;

            bool isDeepWoodsMaxHouse = string.Equals(fullName, DeepWoodsMaxHouseTypeName, StringComparison.Ordinal);
            bool isEastScarpWarpRoom = string.Equals(nameOrUnique, EastScarpValkyrieWarpRoomName, StringComparison.Ordinal);

            if (!isDeepWoodsMaxHouse && !isEastScarpWarpRoom)
                continue;

            this.strippedLocations.Add(new RemovedLocationEntry(location, i));

            if (isDeepWoodsMaxHouse)
                strippedReasons.Add(DeepWoodsMaxHouseTypeName);

            if (isEastScarpWarpRoom)
                strippedReasons.Add(EastScarpValkyrieWarpRoomName);

            Game1.locations.RemoveAt(i);
        }

        if (this.strippedLocations.Count > 0)
        {
            string joined = string.Join(", ", strippedReasons.Distinct().OrderBy(p => p));
            this.Monitor.Log(
                $"Temporarily stripped {this.strippedLocations.Count} known QuickSave-incompatible location(s) before saving: {joined}",
                LogLevel.Warn
            );

            this.ShowPlayer("message.stripped-locations");
        }
    }

    private void RestoreStrippedLocations()
    {
        if (this.strippedLocations.Count == 0)
            return;

        foreach (RemovedLocationEntry entry in this.strippedLocations.OrderBy(entry => entry.Index))
        {
            int index = Math.Min(entry.Index, Game1.locations.Count);
            if (!Game1.locations.Contains(entry.Location))
                Game1.locations.Insert(index, entry.Location);
        }

        this.strippedLocations.Clear();
    }

    private string GetCurrentSaveFolderName()
    {
        return SaveGame.FilterFileName(Game1.GetSaveGameName(false)) + "_" + Game1.uniqueIDForThisGame;
    }

    private string GetCurrentSaveDirectoryPath()
    {
        return Path.Combine(Program.GetSavesFolder(), this.GetCurrentSaveFolderName());
    }

    private string GetLiveCheckpointMarkerPath()
    {
        return Path.Combine(this.GetCurrentSaveDirectoryPath(), LiveCheckpointMarkerFileName);
    }

    private bool HasLiveCheckpointMarker()
    {
        return File.Exists(this.GetLiveCheckpointMarkerPath());
    }

    private void WriteLiveCheckpointMarker()
    {
        string markerPath = this.GetLiveCheckpointMarkerPath();
        Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
        File.WriteAllText(markerPath, "LiveCheckpoint");
        this.liveMarkerConsumedThisSession = true;
        this.Monitor.Log($"Wrote live checkpoint marker to '{markerPath}' and marked it consumed for the current session.", LogLevel.Trace);
    }

    private void TryDeleteLiveCheckpointMarker(string reason)
    {
        string markerPath = this.GetLiveCheckpointMarkerPath();
        if (!File.Exists(markerPath))
            return;

        try
        {
            File.Delete(markerPath);
            this.Monitor.Log($"Deleted live checkpoint marker because {reason}.", LogLevel.Trace);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Failed to delete live checkpoint marker at '{markerPath}': {ex}", LogLevel.Warn);
        }
    }

    private bool TrySyncQuickSaveIntoVanillaSlot()
    {
        string saveFolderName = this.GetCurrentSaveFolderName();
        string saveDirPath = this.GetCurrentSaveDirectoryPath();

        string quickSaveDataPath = Path.Combine(saveDirPath, QuickSaveFileName);
        string quickSaveInfoPath = Path.Combine(saveDirPath, QuickSaveInfoFileName);

        string vanillaDataPath = Path.Combine(saveDirPath, saveFolderName);
        string vanillaInfoPath = Path.Combine(saveDirPath, VanillaSaveInfoFileName);

        if (!File.Exists(quickSaveDataPath) || !File.Exists(quickSaveInfoPath))
        {
            this.Monitor.Log(
                $"QuickSave completed, but the expected QuickSave files were not found. " +
                $"Data='{quickSaveDataPath}', Info='{quickSaveInfoPath}'.",
                LogLevel.Error
            );
            return false;
        }

        File.Copy(quickSaveDataPath, vanillaDataPath, overwrite: true);
        File.Copy(quickSaveInfoPath, vanillaInfoPath, overwrite: true);

        this.WriteLiveCheckpointMarker();

        this.Monitor.Log(
            $"Synced QuickSave files into the vanilla save slot before creating Multi Save backup. " +
            $"VanillaData='{vanillaDataPath}', VanillaInfo='{vanillaInfoPath}'.",
            LogLevel.Trace
        );

        return true;
    }

    private bool TryCreateMultiSaveBackup()
    {
        if (this.multiSaveBackupMethod is null)
            return false;

        this.multiSaveBackupMethod.Invoke(obj: null, parameters: Array.Empty<object>());
        return true;
    }

    private void RegisterWithGmcm()
    {
        IGenericModConfigMenuApi? gmcm = this.Helper.ModRegistry.GetApi<IGenericModConfigMenuApi>(GmcmUniqueId);
        if (gmcm is null)
            return;

        gmcm.Register(
            mod: this.ModManifest,
            reset: () => this.config = new ModConfig(),
            save: () => this.Helper.WriteConfig(this.config)
        );

        gmcm.AddSectionTitle(
            this.ModManifest,
            () => this.T("gmcm.section-title")
        );

        gmcm.AddParagraph(
            this.ModManifest,
            () => this.T("gmcm.paragraph")
        );

        gmcm.AddKeybindList(
            this.ModManifest,
            getValue: () => this.config.SaveKey,
            setValue: value => this.config.SaveKey = value,
            name: () => this.T("gmcm.option.save-key.name"),
            tooltip: () => this.T("gmcm.option.save-key.tooltip")
        );

        gmcm.AddBoolOption(
            this.ModManifest,
            getValue: () => this.config.ShowHudMessages,
            setValue: value => this.config.ShowHudMessages = value,
            name: () => this.T("gmcm.option.show-hud.name"),
            tooltip: () => this.T("gmcm.option.show-hud.tooltip")
        );
    }

    private void LogStartupDetails()
    {
        bool gmcmLoaded = this.Helper.ModRegistry.Get(GmcmUniqueId) is not null;
        bool quickSaveLoaded = this.Helper.ModRegistry.Get(QuickSaveUniqueId) is not null;
        bool multiSaveLoaded = this.Helper.ModRegistry.Get(MultiSaveUniqueId) is not null;

        this.Monitor.Log($"{this.ModManifest.Name} {this.ModManifest.Version} loaded.", LogLevel.Info);
        this.Monitor.Log($"GMCM detected: {gmcmLoaded}", LogLevel.Trace);
        this.Monitor.Log($"QuickSave detected: {quickSaveLoaded}", LogLevel.Trace);
        this.Monitor.Log($"Multi Save - Continued detected: {multiSaveLoaded}", LogLevel.Trace);
        this.Monitor.Log($"Multi Save backup hook resolved: {this.multiSaveBackupMethod is not null}", LogLevel.Trace);
        this.Monitor.Log($"Live checkpoint marker present: {this.HasLiveCheckpointMarker()}", LogLevel.Trace);
    }

    private void ResetTransientState()
    {
        this.state = SaveState.Idle;
        this.quickSaveStartedUtc = DateTime.MinValue;
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadInProgress = false;
        this.RestoreStrippedLocations();
    }

    private string T(string key)
    {
        return this.Helper.Translation.Get(key);
    }

    private void ShowPlayer(string translationKey)
    {
        if (this.config.ShowHudMessages)
            Game1.addHUDMessage(new HUDMessage(this.T(translationKey), HUDMessage.newQuest_type));
    }

    private void WarnPlayer(string translationKey)
    {
        if (this.config.ShowHudMessages)
            Game1.addHUDMessage(new HUDMessage(this.T(translationKey), HUDMessage.error_type));
    }
}
