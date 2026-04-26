using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace MultiSaveCheckpointQuickSaveEdition;

internal sealed class ModConfig
{
    public bool EnableMod { get; set; } = true;
    public KeybindList SaveKey { get; set; } = new(SButton.F6);
    public bool ShowHudMessages { get; set; } = true;

    public bool EnableAutomaticBackups { get; set; } = false;
    public int AutomaticBackupIntervalMinutes { get; set; } = 5;

    public bool AutoLoadLiveCheckpoint { get; set; } = true;
    public bool DeleteMarkerOnNormalSave { get; set; } = true;
    public bool BlockStandardEditionConflict { get; set; } = true;
    public bool RestoreVanillaFilesIfBackupFails { get; set; } = true;

    public int ButtonCooldownMilliseconds { get; set; } = 750;
    public int QuickSaveTimeoutSeconds { get; set; } = 12;
    public int QuickSaveEventGraceMilliseconds { get; set; } = 2500;
    public int AutoLoadTimeoutSeconds { get; set; } = 12;
    public int QuickSaveFreshnessToleranceMilliseconds { get; set; } = 2000;
    public int FileCopyRetryCount { get; set; } = 8;
    public int FileCopyRetryDelayMilliseconds { get; set; } = 100;

    public TimeSpan ButtonCooldown => TimeSpan.FromMilliseconds(Clamp(this.ButtonCooldownMilliseconds, 250, 10000));
    public TimeSpan AutomaticBackupInterval => TimeSpan.FromMinutes(Clamp(this.AutomaticBackupIntervalMinutes, 2, 15));
    public TimeSpan QuickSaveTimeout => TimeSpan.FromSeconds(Clamp(this.QuickSaveTimeoutSeconds, 5, 120));
    public TimeSpan QuickSaveEventGracePeriod => TimeSpan.FromMilliseconds(Clamp(this.QuickSaveEventGraceMilliseconds, 500, 10000));
    public TimeSpan AutoLoadTimeout => TimeSpan.FromSeconds(Clamp(this.AutoLoadTimeoutSeconds, 5, 120));
    public TimeSpan QuickSaveFreshnessTolerance => TimeSpan.FromMilliseconds(Clamp(this.QuickSaveFreshnessToleranceMilliseconds, 0, 10000));
    public TimeSpan FileCopyRetryDelay => TimeSpan.FromMilliseconds(Clamp(this.FileCopyRetryDelayMilliseconds, 25, 1000));
    public int SafeFileCopyRetryCount => Clamp(this.FileCopyRetryCount, 1, 30);

    private static int Clamp(int value, int min, int max)
    {
        return Math.Min(Math.Max(value, min), max);
    }
}
