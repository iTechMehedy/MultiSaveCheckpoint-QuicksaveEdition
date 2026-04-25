using System;
using System.Collections.Generic;
using System.Linq;
using MultiSaveCheckpointQuickSaveEdition.Infrastructure;
using MultiSaveCheckpointQuickSaveEdition.Models;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpointQuickSaveEdition.Services;

internal sealed class LocationCompatibilityGuard
{
    private readonly IMonitor monitor;
    private readonly Action<string> notifyPlayer;
    private readonly List<RemovedLocationEntry> strippedLocations = new();

    public LocationCompatibilityGuard(IMonitor monitor, Action<string> notifyPlayer)
    {
        this.monitor = monitor;
        this.notifyPlayer = notifyPlayer;
    }

    public bool IsCurrentLocationKnownIncompatible(out string reason)
    {
        if (Game1.currentLocation is not null && this.ShouldStrip(Game1.currentLocation, out string? match))
        {
            reason = match!;
            return true;
        }

        reason = string.Empty;
        return false;
    }

    public void StripKnownQuickSaveIncompatibleLocations()
    {
        this.RestoreStrippedLocations();

        List<string> strippedReasons = new();

        for (int index = Game1.locations.Count - 1; index >= 0; index--)
        {
            GameLocation location = Game1.locations[index];
            if (ReferenceEquals(location, Game1.currentLocation))
                continue;

            if (!this.ShouldStrip(location, out string? reason))
                continue;

            this.strippedLocations.Add(new RemovedLocationEntry(location, index));
            strippedReasons.Add(reason!);
            Game1.locations.RemoveAt(index);
        }

        if (this.strippedLocations.Count == 0)
            return;

        string joinedReasons = string.Join(", ", strippedReasons.Distinct().OrderBy(value => value));
        this.monitor.Log(
            $"[MSC-COMPAT-001] Temporarily stripped {this.strippedLocations.Count} known QuickSave-incompatible location(s) before saving: {joinedReasons}",
            LogLevel.Warn
        );

        this.notifyPlayer("message.stripped-locations");
    }

    public void RestoreStrippedLocations()
    {
        if (this.strippedLocations.Count == 0)
            return;

        foreach (RemovedLocationEntry entry in this.strippedLocations.OrderBy(entry => entry.Index))
        {
            int targetIndex = Math.Min(entry.Index, Game1.locations.Count);
            if (!Game1.locations.Contains(entry.Location))
                Game1.locations.Insert(targetIndex, entry.Location);
        }

        this.monitor.Log($"[MSC-COMPAT-002] Restored {this.strippedLocations.Count} temporarily stripped location(s).", LogLevel.Trace);
        this.strippedLocations.Clear();
    }

    private bool ShouldStrip(GameLocation location, out string? reason)
    {
        string? fullName = location.GetType().FullName;
        if (string.Equals(fullName, ModConstants.DeepWoodsMaxHouseTypeName, StringComparison.Ordinal))
        {
            reason = ModConstants.DeepWoodsMaxHouseTypeName;
            return true;
        }

        if (string.Equals(location.NameOrUniqueName, ModConstants.EastScarpValkyrieWarpRoomName, StringComparison.Ordinal))
        {
            reason = ModConstants.EastScarpValkyrieWarpRoomName;
            return true;
        }

        reason = null;
        return false;
    }
}
