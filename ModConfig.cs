using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace MultiSaveCheckpointQuicksaveEdition;

internal sealed class ModConfig
{
    public KeybindList SaveKey { get; set; } = new(SButton.F6);
    public bool ShowHudMessages { get; set; } = true;
}
