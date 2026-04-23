using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace MultiSaveCheckpoint;

internal sealed class ModConfig
{
    public KeybindList SaveKey { get; set; } = new(SButton.F6);
    public bool EnableEmergencyMode { get; set; } = false;
    public bool PreferQuickSaveApi { get; set; } = true;
    public bool ShowHudMessages { get; set; } = true;
}
