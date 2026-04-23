using System;
using System.Xml.Linq;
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
    private const string QuickSaveFileName = "Quicksave";
    private const string QuickSaveInfoFileName = "Quicksave_SaveGameInfo";
    private const string VanillaSaveInfoFileName = "SaveGameInfo";
    private const string LoadStyleLive = "LiveCheckpoint";
    private const string LoadStyleMorning = "MorningCheckpoint";
    private const string LiveCheckpointMarkerFileName = "CheckpointBridge_Live.marker";

    private enum SaveState
    {
        Idle,
        WaitingForQuickSave,
        CreatingMultiSaveBackup
    }

    private ModConfig config = null!;
    private IQuickSaveApi? quickSaveApi;
    private MethodInfo? multiSaveBackupMethod;
    private SaveState state = SaveState.Idle;
    private DateTime lastButtonPressedUtc = DateTime.MinValue;
    private bool pendingAutoQuickLoad;
    private bool autoQuickLoadInProgress;
    private bool liveMarkerConsumedThisSession;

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
        this.ResetState();

        if (this.GetNormalizedLoadStyle() == LoadStyleLive && this.HasLiveCheckpointMarker() && !this.liveMarkerConsumedThisSession)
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

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (!this.pendingAutoQuickLoad)
            return;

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
            this.Monitor.Log($"Failed to trigger QuickSave live checkpoint load: {ex}", LogLevel.Error);
            this.WarnPlayer("error.live-load-blocked");
        }
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        this.liveMarkerConsumedThisSession = false;
        this.ResetState();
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

        bool started;
        try
        {
            started = this.quickSaveApi.TrySave(this.ModManifest);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Failed to trigger QuickSave API: {ex}", LogLevel.Error);
            this.WarnPlayer("error.quicksave-blocked");
            return;
        }

        if (!started)
        {
            this.WarnPlayer("error.quicksave-blocked");
            return;
        }

        this.state = SaveState.WaitingForQuickSave;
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
            this.ResetState();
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



    private string GetNormalizedLoadStyle()
    {
        string value = this.config.LoadStyle?.Trim() ?? string.Empty;

        if (value.Equals(LoadStyleMorning, StringComparison.OrdinalIgnoreCase))
            return LoadStyleMorning;

        if (value.Equals(LoadStyleLive, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(value))
            return LoadStyleLive;

        return string.Empty;
    }

    private bool ApplyLoadStyleToVanillaSlot(string vanillaDataPath, string vanillaInfoPath)
    {
        string loadStyle = this.GetNormalizedLoadStyle();
        if (loadStyle == LoadStyleLive)
            return true;

        if (loadStyle != LoadStyleMorning)
        {
            this.Monitor.Log($"Invalid LoadStyle config value '{this.config.LoadStyle}'. Expected '{LoadStyleLive}' or '{LoadStyleMorning}'.", LogLevel.Error);
            this.WarnPlayer("error.invalid-load-style");
            return false;
        }

        try
        {
            XDocument doc = XDocument.Load(vanillaDataPath);
            XElement? root = doc.Root;
            if (root is null)
                throw new InvalidOperationException("Save XML root was missing.");

            XElement? player = root.Element("player");
            if (player is null)
                throw new InvalidOperationException("Save XML player node was missing.");

            string bedX = this.GetVectorElementValueOrDefault(player, "mostRecentBed", "X", "0");
            string bedY = this.GetVectorElementValueOrDefault(player, "mostRecentBed", "Y", "0");
            string bedLocation = this.GetElementValueOrDefault(player, "mostRecentBedLocation", "FarmHouse");

            this.SetOrCreateElementValue(root, "timeOfDay", "600");
            this.SetOrCreateElementValue(root, "newDay", "true");
            this.SetOrCreateElementValue(root, "dayTimeMoneyBox", "true");

            this.SetOrCreateElementValue(player, "faceDirection", "2");
            this.SetOrCreateElementValue(player, "FacingDirection", "2");
            this.SetOrCreateElementValue(player, "currentLocation", bedLocation);
            this.SetOrCreateElementValue(player, "currentLocationName", bedLocation);
            this.SetOrCreateElementValue(player, "lastSleepLocation", bedLocation);
            this.SetVector2ElementValue(player, "Position", bedX, bedY);
            this.SetVector2ElementValue(player, "position", bedX, bedY);
            this.SetVector2ElementValue(player, "mostRecentBed", bedX, bedY);

            doc.Save(vanillaDataPath);

            this.Monitor.Log(
                $"Applied MorningCheckpoint load style to the synced vanilla save slot using bed position X={bedX}, Y={bedY}, Location='{bedLocation}'.",
                LogLevel.Info
            );
            this.ShowPlayer("message.morning-style-applied");
            return true;
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Failed to apply MorningCheckpoint load style: {ex}", LogLevel.Error);
            return false;
        }
    }

    private void SetOrCreateElementValue(XElement parent, string name, string value)
    {
        XElement? child = parent.Element(name);
        if (child is null)
        {
            child = new XElement(name);
            parent.Add(child);
        }

        child.Value = value;
    }

    private void SetVector2ElementValue(XElement parent, string name, string x, string y)
    {
        XElement? child = parent.Element(name);
        if (child is null)
        {
            child = new XElement(name);
            parent.Add(child);
        }

        XElement? xNode = child.Element("X");
        if (xNode is null)
        {
            xNode = new XElement("X");
            child.Add(xNode);
        }

        XElement? yNode = child.Element("Y");
        if (yNode is null)
        {
            yNode = new XElement("Y");
            child.Add(yNode);
        }

        xNode.Value = x;
        yNode.Value = y;
    }

    private string GetElementValueOrDefault(XElement parent, string name, string fallback)
    {
        return parent.Element(name)?.Value ?? fallback;
    }

    private string GetVectorElementValueOrDefault(XElement parent, string nodeName, string axisName, string fallback)
    {
        return parent.Element(nodeName)?.Element(axisName)?.Value ?? fallback;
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
        this.Monitor.Log($"Wrote live checkpoint marker to '{markerPath}'.", LogLevel.Trace);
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

        if (!this.ApplyLoadStyleToVanillaSlot(vanillaDataPath, vanillaInfoPath))
            return false;

        if (this.GetNormalizedLoadStyle() == LoadStyleLive)
            this.WriteLiveCheckpointMarker();
        else
            this.TryDeleteLiveCheckpointMarker("MorningCheckpoint style was selected");

        this.Monitor.Log(
            $"Synced QuickSave files into the vanilla save slot before creating Multi Save backup. " +
            $"VanillaData='{vanillaDataPath}', VanillaInfo='{vanillaInfoPath}', LoadStyle='{this.GetNormalizedLoadStyle()}'.",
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


        gmcm.AddTextOption(
            this.ModManifest,
            getValue: () => this.GetNormalizedLoadStyle() == string.Empty ? LoadStyleLive : this.GetNormalizedLoadStyle(),
            setValue: value => this.config.LoadStyle = value,
            name: () => this.T("gmcm.option.load-style.name"),
            tooltip: () => this.T("gmcm.option.load-style.tooltip"),
            allowedValues: new[] { LoadStyleLive, LoadStyleMorning },
            formatAllowedValue: value => value == LoadStyleMorning
                ? this.T("gmcm.option.load-style.morning")
                : this.T("gmcm.option.load-style.live")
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
        this.Monitor.Log($"LoadStyle: {this.GetNormalizedLoadStyle()}", LogLevel.Trace);
        this.Monitor.Log($"Live checkpoint marker present: {this.HasLiveCheckpointMarker()}", LogLevel.Trace);
    }

    private void ResetState()
    {
        this.state = SaveState.Idle;
        this.pendingAutoQuickLoad = false;
        this.autoQuickLoadInProgress = false;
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
