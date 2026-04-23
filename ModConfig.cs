using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace MultiSaveCheckpoint;

internal sealed class ModConfig
{
    public KeybindList SaveKey { get; set; } = new(SButton.F6);
    public string LoadStyle { get; set; } = "LiveCheckpoint";
    public bool ShowHudMessages { get; set; } = true;
}
