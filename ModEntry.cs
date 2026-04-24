using System;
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

    public override void Entry(IModHelper helper)
    {
        this.config = helper.ReadConfig<ModConfig>();

        helper.Events.GameLoop.GameLaunched += this.OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += this.OnSaveLoaded;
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
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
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
            this.quickSaveApi.SavedEvent -= this.OnQuickSaveSaved;

        this.quickSaveApi = newApi;

        if (this.quickSaveApi is not null)
            this.quickSaveApi.SavedEvent += this.OnQuickSaveSaved;
    }

    private void ResolveMultiSaveBackupHook()
    {
        Type? multiSaveType = AppDomain.CurrentDomain
            .GetAssemblies()
            .Select(assembly => assembly.GetType(MultiSaveTypeName, throwOnError: false))
            .FirstOrDefault(type => type is not null);

        this.multiSaveBackupMethod = multiSaveType?.GetMethod("SaveBackup", BindingFlags.NonPublic | BindingFlags.Static);
    }


    private bool TrySyncQuickSaveIntoVanillaSlot()
    {
        string saveFolderName = SaveGame.FilterFileName(Game1.GetSaveGameName(false)) + "_" + Game1.uniqueIDForThisGame;
        string saveDirPath = Path.Combine(Program.GetSavesFolder(), saveFolderName);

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
    }

    private void ResetState()
    {
        this.state = SaveState.Idle;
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
