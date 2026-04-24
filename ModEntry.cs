using System;
using System.Collections.Generic;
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
    private const string SaveMenuTypeName = "StardewValley.Menus.SaveGameMenu";
    private const string GmcmUniqueId = "spacechase0.GenericModConfigMenu";

    private static readonly TimeSpan ButtonCooldown = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(20);
    private const int SaveFailureGraceTicks = 5;

    // Known incompatible mods which always break checkpoint saving.
    // Emergency Mode does NOT override these, because the bad state isn't something this mod can safely strip.
    private static readonly HashSet<string> KnownIncompatibleModNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unlockable Bundles"
    };

    // Known incompatible runtime types which can be temporarily stripped in Emergency Mode.
    private static readonly HashSet<string> KnownIncompatibleRuntimeTypeNames = new(StringComparer.Ordinal)
    {
        "FarmTypeManager.Monsters.MummyFTM"
    };

    private enum SaveState
    {
        Idle,
        OpeningSaveMenu,
        WaitingForVanillaSave,
        CreatingMultiSaveBackup
    }

    private sealed class StrippedCharacterEntry
    {
        public GameLocation Location { get; }
        public NPC Character { get; }

        public StrippedCharacterEntry(GameLocation location, NPC character)
        {
            this.Location = location;
            this.Character = character;
        }
    }

    private ModConfig config = null!;
    private MethodInfo? multiSaveBackupMethod;
    private Type? saveMenuType;
    private SaveState state = SaveState.Idle;
    private DateTime stateChangedUtc = DateTime.MinValue;
    private DateTime lastButtonPressedUtc = DateTime.MinValue;
    private int saveMenuClosedTicks = 0;
    private readonly List<StrippedCharacterEntry> strippedCharacters = new();

    public override void Entry(IModHelper helper)
    {
        this.config = helper.ReadConfig<ModConfig>();

        helper.Events.GameLoop.GameLaunched += this.OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += this.OnSaveLoaded;
        helper.Events.GameLoop.UpdateTicked += this.OnUpdateTicked;
        helper.Events.Input.ButtonPressed += this.OnButtonPressed;
        helper.Events.GameLoop.Saved += this.OnSaved;
        helper.Events.GameLoop.ReturnedToTitle += this.OnReturnedToTitle;
    }

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        this.ResolveHooks();
        this.RegisterWithGmcm();
        this.LogStartupDetails();
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        this.ResolveHooks();
        this.ResetState();
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        this.ResetState();
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (this.state == SaveState.Idle)
            return;

        if (this.state == SaveState.WaitingForVanillaSave)
        {
            if (Game1.activeClickableMenu is null)
            {
                this.saveMenuClosedTicks++;

                if (this.saveMenuClosedTicks > SaveFailureGraceTicks)
                {
                    this.Monitor.Log(
                        "Vanilla save menu closed and the Saved event did not fire within the grace period. " +
                        "The checkpoint save likely failed because another mod blocked serialization.",
                        LogLevel.Warn
                    );

                    this.WarnPlayer("error.save-failed");
                    this.ResetState();
                    return;
                }
            }
            else
            {
                this.saveMenuClosedTicks = 0;
            }
        }

        if (DateTime.UtcNow - this.stateChangedUtc < SaveTimeout)
            return;

        this.Monitor.Log($"Checkpoint save timed out while in state '{this.state}'. Resetting internal state.", LogLevel.Warn);
        this.WarnPlayer("error.timeout");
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

        if (this.state != SaveState.Idle)
        {
            this.WarnPlayer("error.already-running");
            return;
        }

        if (Game1.activeClickableMenu is not null)
        {
            this.WarnPlayer("error.close-menus");
            return;
        }

        if (Game1.currentMinigame is not null)
        {
            this.WarnPlayer("error.minigame");
            return;
        }

        if (Game1.dialogueUp)
        {
            this.WarnPlayer("error.dialogue");
            return;
        }

        if (Game1.fadeToBlack)
        {
            this.WarnPlayer("error.fade");
            return;
        }

        if (Game1.eventUp || Game1.CurrentEvent is not null)
        {
            this.WarnPlayer("error.event");
            return;
        }

        string? incompatibleModName = this.GetKnownIncompatibleLoadedModName();
        if (incompatibleModName is not null)
        {
            this.Monitor.Log(
                $"Checkpoint saving was blocked because the loaded mod '{incompatibleModName}' is known to break mid-day save serialization.",
                LogLevel.Warn
            );

            this.WarnPlayer("error.known-incompatible-mod");
            return;
        }

        List<StrippedCharacterEntry> incompatibleRuntimeEntries = this.GetKnownIncompatibleRuntimeEntries();
        if (incompatibleRuntimeEntries.Count > 0 && !this.config.EnableEmergencyMode)
        {
            string joinedTypes = string.Join(", ", incompatibleRuntimeEntries
                .Select(entry => entry.Character.GetType().FullName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct());

            this.Monitor.Log(
                $"Checkpoint saving was blocked because the current world contains known incompatible runtime objects: {joinedTypes}. " +
                "Enable Emergency Mode to strip these objects before saving.",
                LogLevel.Warn
            );

            this.WarnPlayer("error.known-incompatible-runtime");
            return;
        }

        if (incompatibleRuntimeEntries.Count > 0 && this.config.EnableEmergencyMode)
        {
            this.StripRuntimeEntries(incompatibleRuntimeEntries);
        }

        this.ResolveHooks();

        if (this.saveMenuType is null)
        {
            this.Monitor.Log("Could not find StardewValley.Menus.SaveGameMenu. The game may have changed its save UI internals.", LogLevel.Error);
            this.WarnPlayer("error.save-menu-not-found");
            this.RestoreStrippedRuntimeEntries();
            return;
        }

        if (this.Helper.ModRegistry.Get(MultiSaveUniqueId) is null)
        {
            this.Monitor.Log("Required dependency recon88.MultiSave is not loaded.", LogLevel.Error);
            this.WarnPlayer("error.multisave-not-loaded");
            this.RestoreStrippedRuntimeEntries();
            return;
        }

        if (this.multiSaveBackupMethod is null)
        {
            this.Monitor.Log("Could not find Multi Save - Continued's internal backup method. Make sure the installed version is supported.", LogLevel.Error);
            this.WarnPlayer("error.multisave-hook-missing");
            this.RestoreStrippedRuntimeEntries();
            return;
        }

        try
        {
            this.SetState(SaveState.OpeningSaveMenu);

            object? saveMenu = Activator.CreateInstance(this.saveMenuType, nonPublic: true);
            if (saveMenu is not StardewValley.Menus.IClickableMenu clickableMenu)
                throw new InvalidOperationException("SaveGameMenu instance could not be created as an IClickableMenu.");

            Game1.activeClickableMenu = clickableMenu;
            this.SetState(SaveState.WaitingForVanillaSave);
            this.saveMenuClosedTicks = 0;

            this.ShowPlayer("message.saving");
            this.Monitor.Log("Opened the vanilla save menu for a checkpoint save.", LogLevel.Info);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Failed to open the vanilla save menu: {ex}", LogLevel.Error);
            this.WarnPlayer("error.open-save-menu");
            this.ResetState();
        }
    }

    private void OnSaved(object? sender, SavedEventArgs e)
    {
        if (this.state != SaveState.WaitingForVanillaSave)
            return;

        this.SetState(SaveState.CreatingMultiSaveBackup);

        try
        {
            this.Monitor.Log("Vanilla save finished. Asking Multi Save - Continued to create a backup save point.", LogLevel.Info);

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
            this.Monitor.Log($"Checkpoint backup failed: {root}", LogLevel.Error);
            this.WarnPlayer("error.multisave-backup");
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Checkpoint backup failed: {ex}", LogLevel.Error);
            this.WarnPlayer("error.multisave-backup");
        }
        finally
        {
            this.ResetState();
        }
    }

    private bool TryCreateMultiSaveBackup()
    {
        if (this.multiSaveBackupMethod is null)
            return false;

        this.multiSaveBackupMethod.Invoke(obj: null, parameters: Array.Empty<object>());
        return true;
    }

    private string? GetKnownIncompatibleLoadedModName()
    {
        foreach (IManifest manifest in this.Helper.ModRegistry.GetAll().Select(mod => mod.Manifest))
        {
            if (KnownIncompatibleModNames.Contains(manifest.Name))
                return manifest.Name;
        }

        return null;
    }

    private List<StrippedCharacterEntry> GetKnownIncompatibleRuntimeEntries()
    {
        List<StrippedCharacterEntry> result = new();

        foreach (GameLocation location in Game1.locations)
        {
            foreach (NPC character in location.characters)
            {
                string? fullName = character.GetType().FullName;
                if (fullName is not null && KnownIncompatibleRuntimeTypeNames.Contains(fullName))
                    result.Add(new StrippedCharacterEntry(location, character));
            }
        }

        return result;
    }

    private void StripRuntimeEntries(List<StrippedCharacterEntry> entries)
    {
        this.RestoreStrippedRuntimeEntries();

        foreach (StrippedCharacterEntry entry in entries)
        {
            if (entry.Location.characters.Contains(entry.Character))
            {
                entry.Location.characters.Remove(entry.Character);
                this.strippedCharacters.Add(entry);
            }
        }

        if (this.strippedCharacters.Count > 0)
        {
            string joinedTypes = string.Join(", ", this.strippedCharacters
                .Select(entry => entry.Character.GetType().FullName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct());

            this.Monitor.Log(
                $"Emergency Mode stripped {this.strippedCharacters.Count} known incompatible runtime object(s) before saving: {joinedTypes}",
                LogLevel.Warn
            );

            this.ShowPlayer("message.emergency-stripped");
        }
    }

    private void RestoreStrippedRuntimeEntries()
    {
        if (this.strippedCharacters.Count == 0)
            return;

        foreach (StrippedCharacterEntry entry in this.strippedCharacters)
        {
            if (!entry.Location.characters.Contains(entry.Character))
                entry.Location.characters.Add(entry.Character);
        }

        this.strippedCharacters.Clear();
    }

    private void ResolveHooks()
    {
        this.ResolveSaveMenuType();
        this.ResolveMultiSaveBackupHook();
    }

    private void ResolveSaveMenuType()
    {
        this.saveMenuType = typeof(Game1).Assembly.GetType(SaveMenuTypeName, throwOnError: false);
    }

    private void ResolveMultiSaveBackupHook()
    {
        Type? multiSaveType = AppDomain.CurrentDomain
            .GetAssemblies()
            .Select(assembly => assembly.GetType(MultiSaveTypeName, throwOnError: false))
            .FirstOrDefault(type => type is not null);

        this.multiSaveBackupMethod = multiSaveType?.GetMethod("SaveBackup", BindingFlags.NonPublic | BindingFlags.Static);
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
            getValue: () => this.config.EnableEmergencyMode,
            setValue: value => this.config.EnableEmergencyMode = value,
            name: () => this.T("gmcm.option.emergency-mode.name"),
            tooltip: () => this.T("gmcm.option.emergency-mode.tooltip")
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
        bool multiSaveLoaded = this.Helper.ModRegistry.Get(MultiSaveUniqueId) is not null;
        string? incompatibleModName = this.GetKnownIncompatibleLoadedModName();

        this.Monitor.Log($"{this.ModManifest.Name} {this.ModManifest.Version} loaded.", LogLevel.Info);
        this.Monitor.Log($"GMCM detected: {gmcmLoaded}", LogLevel.Trace);
        this.Monitor.Log($"Multi Save - Continued detected: {multiSaveLoaded}", LogLevel.Trace);
        this.Monitor.Log($"Save menu resolved: {this.saveMenuType is not null}", LogLevel.Trace);
        this.Monitor.Log($"Multi Save backup hook resolved: {this.multiSaveBackupMethod is not null}", LogLevel.Trace);
        this.Monitor.Log($"Emergency Mode enabled: {this.config.EnableEmergencyMode}", LogLevel.Trace);

        if (incompatibleModName is not null)
        {
            this.Monitor.Log(
                $"Known incompatible mod detected for mid-day checkpoint saving: {incompatibleModName}. Checkpoint hotkey will be blocked while it is installed.",
                LogLevel.Warn
            );
        }
    }

    private string T(string key)
    {
        return this.Helper.Translation.Get(key);
    }

    private void SetState(SaveState newState)
    {
        this.state = newState;
        this.stateChangedUtc = DateTime.UtcNow;

        if (newState != SaveState.WaitingForVanillaSave)
            this.saveMenuClosedTicks = 0;
    }

    private void ResetState()
    {
        this.RestoreStrippedRuntimeEntries();
        this.SetState(SaveState.Idle);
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
