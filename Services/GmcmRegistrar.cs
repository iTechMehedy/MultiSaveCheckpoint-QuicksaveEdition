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
    }
}
