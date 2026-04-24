using System;

namespace MultiSaveCheckpointQuicksaveEdition.Infrastructure;

internal static class ModConstants
{
    public const string MultiSaveUniqueId = "recon88.MultiSave";
    public const string MultiSaveTypeName = "MultiSave.ModEntry";
    public const string QuickSaveUniqueId = "DLX.QuickSave";
    public const string GmcmUniqueId = "spacechase0.GenericModConfigMenu";

    public static readonly TimeSpan ButtonCooldown = TimeSpan.FromSeconds(0.75);
    public static readonly TimeSpan QuickSaveFailureTimeout = TimeSpan.FromSeconds(12);
    public static readonly TimeSpan QuickSaveFailureGracePeriod = TimeSpan.FromSeconds(1);

    public const string QuickSaveFileName = "Quicksave";
    public const string QuickSaveInfoFileName = "Quicksave_SaveGameInfo";
    public const string VanillaSaveInfoFileName = "SaveGameInfo";
    public const string LiveCheckpointMarkerFileName = "CheckpointBridge_Live.marker";

    public const string DeepWoodsMaxHouseTypeName = "DeepWoodsMod.DeepWoodsMaxHouse";
    public const string EastScarpValkyrieWarpRoomName = "EastScarp_ValkyrieWarpRoom";
}
