using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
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
    private const string QuickSaveUniqueId = "DLX.QuickSave";

    private static readonly TimeSpan ButtonCooldown = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(20);
    private const int SaveFailureGraceTicks = 5;
    private const int GraphScanMaxDepth = 10;

    // Runtime types which are known to break mid-day save serialization, but can be stripped in Emergency Mode.
    private static readonly HashSet<string> KnownEmergencyStrippableTypeNames = new(StringComparer.Ordinal)
    {
        "FarmTypeManager.Monsters.MummyFTM",
        "Unlockable_Bundles.Lib.ShopObject"
    };

    private enum SaveState
    {
        Idle,
        OpeningSaveMenu,
        WaitingForVanillaSave,
        WaitingForQuickSave,
        CreatingMultiSaveBackup
    }

    private sealed class StripOperation
    {
        public string TypeName { get; }
        public string Path { get; }
        public Action Apply { get; }
        public Action Restore { get; }

        public StripOperation(string typeName, string path, Action apply, Action restore)
        {
            this.TypeName = typeName;
            this.Path = path;
            this.Apply = apply;
            this.Restore = restore;
        }
    }

    private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceEqualityComparer Instance = new();

        public new bool Equals(object? x, object? y)
        {
            return ReferenceEquals(x, y);
        }

        public int GetHashCode(object obj)
        {
            return RuntimeHelpers.GetHashCode(obj);
        }
    }

    private ModConfig config = null!;
    private MethodInfo? multiSaveBackupMethod;
    private Type? saveMenuType;
    private IQuickSaveApi? quickSaveApi;
    private SaveState state = SaveState.Idle;
    private DateTime stateChangedUtc = DateTime.MinValue;
    private DateTime lastButtonPressedUtc = DateTime.MinValue;
    private int saveMenuClosedTicks = 0;
    private readonly List<StripOperation> activeStripOperations = new();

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

        this.ResolveHooks();

        bool useQuickSaveApi = this.config.PreferQuickSaveApi && this.quickSaveApi is not null;

        if (!useQuickSaveApi)
        {
            List<StripOperation> stripOperations = this.DiscoverStripOperations();
            if (stripOperations.Count > 0 && !this.config.EnableEmergencyMode)
            {
                string joinedTypes = string.Join(", ", stripOperations
                    .Select(operation => operation.TypeName)
                    .Distinct()
                    .OrderBy(name => name));

                this.Monitor.Log(
                    $"Checkpoint saving was blocked because the current save graph contains known incompatible runtime objects: {joinedTypes}. " +
                    "Enable Emergency Mode to try a best-effort checkpoint.",
                    LogLevel.Warn
                );

                this.WarnPlayer("error.known-incompatible-runtime");
                return;
            }

            if (stripOperations.Count > 0 && this.config.EnableEmergencyMode)
                this.ApplyStripOperations(stripOperations);
        }

        if (useQuickSaveApi)
        {
            try
            {
                this.SetState(SaveState.WaitingForQuickSave);

                if (!this.quickSaveApi!.TrySave(this.ModManifest))
                {
                    this.WarnPlayer("error.quicksave-blocked");
                    this.ResetState();
                    return;
                }

                this.ShowPlayer("message.saving");
                this.Monitor.Log("Triggered QuickSave API for a checkpoint save.", LogLevel.Info);
                return;
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Failed to trigger QuickSave API: {ex}", LogLevel.Error);
                this.WarnPlayer("error.quicksave-blocked");
                this.ResetState();
                return;
            }
        }

        if (this.saveMenuType is null)
        {
            this.Monitor.Log("Could not find StardewValley.Menus.SaveGameMenu. The game may have changed its save UI internals.", LogLevel.Error);
            this.WarnPlayer("error.save-menu-not-found");
            this.RestoreStripOperations();
            return;
        }

        if (this.Helper.ModRegistry.Get(MultiSaveUniqueId) is null)
        {
            this.Monitor.Log("Required dependency recon88.MultiSave is not loaded.", LogLevel.Error);
            this.WarnPlayer("error.multisave-not-loaded");
            this.RestoreStripOperations();
            return;
        }

        if (this.multiSaveBackupMethod is null)
        {
            this.Monitor.Log("Could not find Multi Save - Continued's internal backup method. Make sure the installed version is supported.", LogLevel.Error);
            this.WarnPlayer("error.multisave-hook-missing");
            this.RestoreStripOperations();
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

    private List<StripOperation> DiscoverStripOperations()
    {
        List<StripOperation> results = new();
        HashSet<object> visited = new(ReferenceEqualityComparer.Instance);

        foreach (object root in this.GetGraphRoots())
        {
            try
            {
                this.ScanObjectGraph(root, root.GetType().Name, results, visited, depth: 0);
            }
            catch (Exception ex)
            {
                this.Monitor.Log(
                    $"Emergency Mode skipped scanning root '{root.GetType().FullName}' due to reflection scan error: {ex.GetType().Name}: {ex.Message}",
                    LogLevel.Trace
                );
            }
        }

        return results;
    }

    private IEnumerable<object> GetGraphRoots()
    {
        foreach (GameLocation location in Game1.locations)
            yield return location;

        yield return Game1.player;
        yield return Game1.netWorldState;
        yield return Game1.stats;
    }

    private void ScanObjectGraph(object? value, string path, List<StripOperation> results, HashSet<object> visited, int depth)
    {
        if (value is null)
            return;

        Type type = value.GetType();
        if (this.IsSimpleType(type) || depth > GraphScanMaxDepth)
            return;

        if (!type.IsValueType && !visited.Add(value))
            return;

        if (value is Array array)
        {
            this.ScanArray(array, path, results, visited, depth);
            return;
        }

        if (value is IDictionary dictionary)
        {
            this.ScanDictionary(dictionary, path, results, visited, depth);
            return;
        }

        if (value is IList list)
        {
            this.ScanList(list, path, results, visited, depth);
            return;
        }

        foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (field.IsStatic)
                continue;

            object? fieldValue;
            try
            {
                fieldValue = field.GetValue(value);
            }
            catch
            {
                continue;
            }

            if (fieldValue is null)
                continue;

            Type fieldValueType = fieldValue.GetType();
            string fieldPath = path + "." + field.Name;

            if (this.IsKnownEmergencyStrippableType(fieldValueType))
            {
                if (!this.TryCreateFieldStripOperation(value, field, fieldValue, fieldPath, out StripOperation? operation))
                    continue;

                if (operation is not null)
                    results.Add(operation);

                continue;
            }

            try
            {
                this.ScanObjectGraph(fieldValue, fieldPath, results, visited, depth + 1);
            }
            catch
            {
                // best-effort scanning only; skip branches that can't be reflected safely
            }
        }
    }

    private void ScanArray(Array array, string path, List<StripOperation> results, HashSet<object> visited, int depth)
    {
        if (array.Rank != 1)
            return;

        Type elementType = array.GetType().GetElementType() ?? typeof(object);
        if (elementType.IsValueType)
            return;

        int lowerBound = array.GetLowerBound(0);
        int upperBound = array.GetUpperBound(0);

        for (int i = lowerBound; i <= upperBound; i++)
        {
            object? item;
            try
            {
                item = array.GetValue(i);
            }
            catch
            {
                continue;
            }

            if (item is null)
                continue;

            string itemPath = $"{path}[{i}]";

            if (this.IsKnownEmergencyStrippableType(item.GetType()))
            {
                object capturedItem = item;
                int capturedIndex = i;

                StripOperation operation = new(
                    capturedItem.GetType().FullName ?? capturedItem.GetType().Name,
                    itemPath,
                    apply: () => array.SetValue(null, capturedIndex),
                    restore: () => array.SetValue(capturedItem, capturedIndex)
                );

                results.Add(operation);
                continue;
            }

            try
            {
                this.ScanObjectGraph(item, itemPath, results, visited, depth + 1);
            }
            catch
            {
                // best-effort scanning only
            }
        }
    }

    private void ScanDictionary(IDictionary dictionary, string path, List<StripOperation> results, HashSet<object> visited, int depth)
    {
        List<DictionaryEntry> entries = new();
        foreach (DictionaryEntry entry in dictionary)
            entries.Add(entry);

        foreach (DictionaryEntry entry in entries)
        {
            string itemPath = $"{path}[{entry.Key}]";

            bool removeEntry = false;
            string? typeName = null;

            if (entry.Key is not null && this.IsKnownEmergencyStrippableType(entry.Key.GetType()))
            {
                removeEntry = true;
                typeName = entry.Key.GetType().FullName ?? entry.Key.GetType().Name;
            }

            if (entry.Value is not null && this.IsKnownEmergencyStrippableType(entry.Value.GetType()))
            {
                removeEntry = true;
                typeName ??= entry.Value.GetType().FullName ?? entry.Value.GetType().Name;
            }

            if (removeEntry && entry.Key is not null)
            {
                object capturedKey = entry.Key;
                object? capturedValue = entry.Value;

                StripOperation operation = new(
                    typeName ?? "UnknownType",
                    itemPath,
                    apply: () => dictionary.Remove(capturedKey),
                    restore: () => dictionary[capturedKey] = capturedValue
                );

                results.Add(operation);
                continue;
            }

            if (entry.Key is not null)
            {
                try
                {
                    this.ScanObjectGraph(entry.Key, itemPath + ".Key", results, visited, depth + 1);
                }
                catch
                {
                    // best-effort scanning only
                }
            }

            if (entry.Value is not null)
            {
                try
                {
                    this.ScanObjectGraph(entry.Value, itemPath + ".Value", results, visited, depth + 1);
                }
                catch
                {
                    // best-effort scanning only
                }
            }
        }
    }

    private void ScanList(IList list, string path, List<StripOperation> results, HashSet<object> visited, int depth)
    {
        for (int i = 0; i < list.Count; i++)
        {
            object? item;
            try
            {
                item = list[i];
            }
            catch
            {
                continue;
            }

            if (item is null)
                continue;

            string itemPath = $"{path}[{i}]";

            if (this.IsKnownEmergencyStrippableType(item.GetType()))
            {
                object capturedItem = item;
                int capturedIndex = i;

                if (!list.IsReadOnly && !list.IsFixedSize)
                {
                    StripOperation operation = new(
                        capturedItem.GetType().FullName ?? capturedItem.GetType().Name,
                        itemPath,
                        apply: () => list.Remove(capturedItem),
                        restore: () =>
                        {
                            int index = Math.Min(capturedIndex, list.Count);
                            list.Insert(index, capturedItem);
                        }
                    );

                    results.Add(operation);
                }
                else if (!list.IsReadOnly && list.IsFixedSize)
                {
                    StripOperation operation = new(
                        capturedItem.GetType().FullName ?? capturedItem.GetType().Name,
                        itemPath,
                        apply: () => list[capturedIndex] = null,
                        restore: () => list[capturedIndex] = capturedItem
                    );

                    results.Add(operation);
                }

                continue;
            }

            try
            {
                this.ScanObjectGraph(item, itemPath, results, visited, depth + 1);
            }
            catch
            {
                // best-effort scanning only
            }
        }
    }

    private bool TryCreateFieldStripOperation(object owner, FieldInfo field, object fieldValue, string path, out StripOperation? operation)
    {
        operation = null;

        if (field.IsInitOnly)
            return false;

        if (field.FieldType.IsValueType)
            return false;

        operation = new StripOperation(
            fieldValue.GetType().FullName ?? fieldValue.GetType().Name,
            path,
            apply: () => field.SetValue(owner, null),
            restore: () => field.SetValue(owner, fieldValue)
        );

        return true;
    }

    private bool IsKnownEmergencyStrippableType(Type type)
    {
        string? fullName = type.FullName;
        return fullName is not null && KnownEmergencyStrippableTypeNames.Contains(fullName);
    }

    private bool IsSimpleType(Type type)
    {
        if (type.IsPrimitive || type.IsEnum || type.IsValueType)
            return true;

        if (type == typeof(string) || type == typeof(decimal))
            return true;

        if (typeof(Delegate).IsAssignableFrom(type))
            return true;

        return false;
    }

    private void ApplyStripOperations(List<StripOperation> operations)
    {
        this.RestoreStripOperations();

        foreach (StripOperation operation in operations)
        {
            try
            {
                operation.Apply();
                this.activeStripOperations.Add(operation);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Failed to apply Emergency Mode strip operation for '{operation.TypeName}' at '{operation.Path}': {ex}", LogLevel.Warn);
            }
        }

        if (this.activeStripOperations.Count > 0)
        {
            string joinedTypes = string.Join(", ", this.activeStripOperations
                .Select(operation => operation.TypeName)
                .Distinct()
                .OrderBy(name => name));

            this.Monitor.Log(
                $"Emergency Mode stripped {this.activeStripOperations.Count} incompatible runtime reference(s) before saving: {joinedTypes}",
                LogLevel.Warn
            );

            this.ShowPlayer("message.emergency-stripped");
        }
    }

    private void RestoreStripOperations()
    {
        if (this.activeStripOperations.Count == 0)
            return;

        for (int i = this.activeStripOperations.Count - 1; i >= 0; i--)
        {
            StripOperation operation = this.activeStripOperations[i];
            try
            {
                operation.Restore();
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Failed to restore Emergency Mode strip operation for '{operation.TypeName}' at '{operation.Path}': {ex}", LogLevel.Warn);
            }
        }

        this.activeStripOperations.Clear();
    }

    private void ResolveHooks()
    {
        this.ResolveSaveMenuType();
        this.ResolveMultiSaveBackupHook();
        this.ResolveQuickSaveApi();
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

    private void OnQuickSaveSaved(object sender, IQuickSaveApi.ISavedEventArgs e)
    {
        if (this.state != SaveState.WaitingForQuickSave)
            return;

        this.SetState(SaveState.CreatingMultiSaveBackup);

        try
        {
            this.Monitor.Log("QuickSave finished. Asking Multi Save - Continued to create a backup save point.", LogLevel.Info);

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
            this.Monitor.Log($"Checkpoint backup failed after QuickSave: {root}", LogLevel.Error);
            this.WarnPlayer("error.multisave-backup");
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Checkpoint backup failed after QuickSave: {ex}", LogLevel.Error);
            this.WarnPlayer("error.multisave-backup");
        }
        finally
        {
            this.ResetState();
        }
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
            getValue: () => this.config.PreferQuickSaveApi,
            setValue: value => this.config.PreferQuickSaveApi = value,
            name: () => this.T("gmcm.option.prefer-quicksave.name"),
            tooltip: () => this.T("gmcm.option.prefer-quicksave.tooltip")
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
        bool quickSaveLoaded = this.Helper.ModRegistry.Get(QuickSaveUniqueId) is not null;

        this.Monitor.Log($"{this.ModManifest.Name} {this.ModManifest.Version} loaded.", LogLevel.Info);
        this.Monitor.Log($"GMCM detected: {gmcmLoaded}", LogLevel.Trace);
        this.Monitor.Log($"Multi Save - Continued detected: {multiSaveLoaded}", LogLevel.Trace);
        this.Monitor.Log($"QuickSave detected: {quickSaveLoaded}", LogLevel.Trace);
        this.Monitor.Log($"Save menu resolved: {this.saveMenuType is not null}", LogLevel.Trace);
        this.Monitor.Log($"Multi Save backup hook resolved: {this.multiSaveBackupMethod is not null}", LogLevel.Trace);
        this.Monitor.Log($"Emergency Mode enabled: {this.config.EnableEmergencyMode}", LogLevel.Trace);
        this.Monitor.Log($"Prefer QuickSave API: {this.config.PreferQuickSaveApi}", LogLevel.Trace);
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
        this.RestoreStripOperations();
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
