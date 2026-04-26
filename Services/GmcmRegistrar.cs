using System;
using MultiSaveCheckpointQuickSaveEdition.Infrastructure;
using StardewModdingAPI;

namespace MultiSaveCheckpointQuickSaveEdition.Services;

internal sealed class GmcmRegistrar
{
    private readonly IModHelper helper;
    private readonly IManifest manifest;
    private readonly Func<string, string> translate;

    public GmcmRegistrar(IModHelper helper, IManifest manifest, Func<string, string> translate)
    {
        this.helper = helper;
        this.manifest = manifest;
        this.translate = translate;
    }

    public void Register(Func<ModConfig> getConfig, Action<ModConfig> replaceConfig)
    {
        IGenericModConfigMenuApi? gmcm = this.helper.ModRegistry.GetApi<IGenericModConfigMenuApi>(ModConstants.GmcmUniqueId);
        if (gmcm is null)
            return;

        gmcm.Register(
            mod: this.manifest,
            reset: () => replaceConfig(new ModConfig()),
            save: () => this.helper.WriteConfig(getConfig())
        );

        gmcm.AddSectionTitle(this.manifest, () => this.T("gmcm.section-title"));
        gmcm.AddParagraph(this.manifest, () => this.T("gmcm.paragraph"));

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().EnableMod,
            value => getConfig().EnableMod = value,
            () => this.T("gmcm.option.enable-mod.name"),
            () => this.T("gmcm.option.enable-mod.tooltip")
        );

        gmcm.AddKeybindList(
            this.manifest,
            () => getConfig().SaveKey,
            value => getConfig().SaveKey = value,
            () => this.T("gmcm.option.save-key.name"),
            () => this.T("gmcm.option.save-key.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().ShowHudMessages,
            value => getConfig().ShowHudMessages = value,
            () => this.T("gmcm.option.show-hud.name"),
            () => this.T("gmcm.option.show-hud.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().AutoLoadLiveCheckpoint,
            value => getConfig().AutoLoadLiveCheckpoint = value,
            () => this.T("gmcm.option.auto-load.name"),
            () => this.T("gmcm.option.auto-load.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().DeleteMarkerOnNormalSave,
            value => getConfig().DeleteMarkerOnNormalSave = value,
            () => this.T("gmcm.option.delete-marker-normal-save.name"),
            () => this.T("gmcm.option.delete-marker-normal-save.tooltip")
        );
        
        gmcm.AddSectionTitle(this.manifest, () => this.T("gmcm.automatic-section-title"));

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().EnableAutomaticBackups,
            value => getConfig().EnableAutomaticBackups = value,
            () => this.T("gmcm.option.enable-automatic-backups.name"),
            () => this.T("gmcm.option.enable-automatic-backups.tooltip")
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().AutomaticBackupIntervalMinutes,
            value => getConfig().AutomaticBackupIntervalMinutes = value,
            () => this.T("gmcm.option.automatic-backup-interval.name"),
            () => this.T("gmcm.option.automatic-backup-interval.tooltip"),
            min: 2,
            max: 15,
            interval: 1,
            formatValue: value => $"{value} min"
        );

        gmcm.AddSectionTitle(this.manifest, () => this.T("gmcm.advanced-section-title"));

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().BlockStandardEditionConflict,
            value => getConfig().BlockStandardEditionConflict = value,
            () => this.T("gmcm.option.block-standard-edition.name"),
            () => this.T("gmcm.option.block-standard-edition.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            () => getConfig().RestoreVanillaFilesIfBackupFails,
            value => getConfig().RestoreVanillaFilesIfBackupFails = value,
            () => this.T("gmcm.option.restore-vanilla-on-backup-fail.name"),
            () => this.T("gmcm.option.restore-vanilla-on-backup-fail.tooltip")
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().ButtonCooldownMilliseconds,
            value => getConfig().ButtonCooldownMilliseconds = value,
            () => this.T("gmcm.option.button-cooldown.name"),
            () => this.T("gmcm.option.button-cooldown.tooltip"),
            min: 250,
            max: 10000,
            interval: 250,
            formatValue: value => $"{value} ms"
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().QuickSaveTimeoutSeconds,
            value => getConfig().QuickSaveTimeoutSeconds = value,
            () => this.T("gmcm.option.quicksave-timeout.name"),
            () => this.T("gmcm.option.quicksave-timeout.tooltip"),
            min: 5,
            max: 120,
            interval: 5,
            formatValue: value => $"{value}s"
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().QuickSaveEventGraceMilliseconds,
            value => getConfig().QuickSaveEventGraceMilliseconds = value,
            () => this.T("gmcm.option.quicksave-event-grace.name"),
            () => this.T("gmcm.option.quicksave-event-grace.tooltip"),
            min: 500,
            max: 10000,
            interval: 250,
            formatValue: value => $"{value} ms"
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().AutoLoadTimeoutSeconds,
            value => getConfig().AutoLoadTimeoutSeconds = value,
            () => this.T("gmcm.option.auto-load-timeout.name"),
            () => this.T("gmcm.option.auto-load-timeout.tooltip"),
            min: 5,
            max: 120,
            interval: 5,
            formatValue: value => $"{value}s"
        );

        gmcm.AddSectionTitle(this.manifest, () => this.T("gmcm.developer-section-title"));

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().QuickSaveFreshnessToleranceMilliseconds,
            value => getConfig().QuickSaveFreshnessToleranceMilliseconds = value,
            () => this.T("gmcm.option.freshness-tolerance.name"),
            () => this.T("gmcm.option.freshness-tolerance.tooltip"),
            min: 0,
            max: 10000,
            interval: 250,
            formatValue: value => $"{value} ms"
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().FileCopyRetryCount,
            value => getConfig().FileCopyRetryCount = value,
            () => this.T("gmcm.option.copy-retry-count.name"),
            () => this.T("gmcm.option.copy-retry-count.tooltip"),
            min: 1,
            max: 30,
            interval: 1,
            formatValue: value => $"{value}"
        );

        gmcm.AddNumberOption(
            this.manifest,
            () => getConfig().FileCopyRetryDelayMilliseconds,
            value => getConfig().FileCopyRetryDelayMilliseconds = value,
            () => this.T("gmcm.option.copy-retry-delay.name"),
            () => this.T("gmcm.option.copy-retry-delay.tooltip"),
            min: 25,
            max: 1000,
            interval: 25,
            formatValue: value => $"{value} ms"
        );
    }

    private string T(string key)
    {
        return this.translate(key);
    }
}
