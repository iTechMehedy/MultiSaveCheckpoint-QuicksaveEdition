using System;
using MultiSaveCheckpointQuicksaveEdition.Infrastructure;
using StardewModdingAPI;

namespace MultiSaveCheckpointQuicksaveEdition.Services;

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

        gmcm.AddSectionTitle(this.manifest, () => this.translate("gmcm.section-title"));
        gmcm.AddParagraph(this.manifest, () => this.translate("gmcm.paragraph"));

        gmcm.AddBoolOption(
            this.manifest,
            getValue: () => getConfig().EnableMod,
            setValue: value => getConfig().EnableMod = value,
            name: () => this.translate("gmcm.option.enable-mod.name"),
            tooltip: () => this.translate("gmcm.option.enable-mod.tooltip")
        );

        gmcm.AddKeybindList(
            this.manifest,
            getValue: () => getConfig().SaveKey,
            setValue: value => getConfig().SaveKey = value,
            name: () => this.translate("gmcm.option.save-key.name"),
            tooltip: () => this.translate("gmcm.option.save-key.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            getValue: () => getConfig().ShowHudMessages,
            setValue: value => getConfig().ShowHudMessages = value,
            name: () => this.translate("gmcm.option.show-hud.name"),
            tooltip: () => this.translate("gmcm.option.show-hud.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            getValue: () => getConfig().AutoLoadLiveCheckpoint,
            setValue: value => getConfig().AutoLoadLiveCheckpoint = value,
            name: () => this.translate("gmcm.option.auto-load.name"),
            tooltip: () => this.translate("gmcm.option.auto-load.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            getValue: () => getConfig().DeleteMarkerOnNormalSave,
            setValue: value => getConfig().DeleteMarkerOnNormalSave = value,
            name: () => this.translate("gmcm.option.delete-marker-normal-save.name"),
            tooltip: () => this.translate("gmcm.option.delete-marker-normal-save.tooltip")
        );

        gmcm.AddSectionTitle(this.manifest, () => this.translate("gmcm.advanced-section-title"));

        gmcm.AddBoolOption(
            this.manifest,
            getValue: () => getConfig().BlockStandardEditionConflict,
            setValue: value => getConfig().BlockStandardEditionConflict = value,
            name: () => this.translate("gmcm.option.block-standard-edition.name"),
            tooltip: () => this.translate("gmcm.option.block-standard-edition.tooltip")
        );

        gmcm.AddBoolOption(
            this.manifest,
            getValue: () => getConfig().RestoreVanillaFilesIfBackupFails,
            setValue: value => getConfig().RestoreVanillaFilesIfBackupFails = value,
            name: () => this.translate("gmcm.option.restore-vanilla-on-backup-fail.name"),
            tooltip: () => this.translate("gmcm.option.restore-vanilla-on-backup-fail.tooltip")
        );

        gmcm.AddNumberOption(
            this.manifest,
            getValue: () => getConfig().ButtonCooldownMilliseconds,
            setValue: value => getConfig().ButtonCooldownMilliseconds = value,
            name: () => this.translate("gmcm.option.button-cooldown.name"),
            tooltip: () => this.translate("gmcm.option.button-cooldown.tooltip"),
            min: 250,
            max: 10000,
            interval: 250,
            formatValue: value => $"{value} ms"
        );

        gmcm.AddNumberOption(
            this.manifest,
            getValue: () => getConfig().QuickSaveTimeoutSeconds,
            setValue: value => getConfig().QuickSaveTimeoutSeconds = value,
            name: () => this.translate("gmcm.option.quicksave-timeout.name"),
            tooltip: () => this.translate("gmcm.option.quicksave-timeout.tooltip"),
            min: 5,
            max: 120,
            interval: 5,
            formatValue: value => $"{value}s"
        );

        gmcm.AddNumberOption(
            this.manifest,
            getValue: () => getConfig().QuickSaveEventGraceMilliseconds,
            setValue: value => getConfig().QuickSaveEventGraceMilliseconds = value,
            name: () => this.translate("gmcm.option.quicksave-event-grace.name"),
            tooltip: () => this.translate("gmcm.option.quicksave-event-grace.tooltip"),
            min: 500,
            max: 10000,
            interval: 250,
            formatValue: value => $"{value} ms"
        );

        gmcm.AddNumberOption(
            this.manifest,
            getValue: () => getConfig().AutoLoadTimeoutSeconds,
            setValue: value => getConfig().AutoLoadTimeoutSeconds = value,
            name: () => this.translate("gmcm.option.auto-load-timeout.name"),
            tooltip: () => this.translate("gmcm.option.auto-load-timeout.tooltip"),
            min: 5,
            max: 120,
            interval: 5,
            formatValue: value => $"{value}s"
        );
    }
}
