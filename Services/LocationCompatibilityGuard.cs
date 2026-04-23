using System;
using System.Collections.Generic;
using System.Linq;
using MultiSaveCheckpoint.Infrastructure;
using MultiSaveCheckpoint.Models;
using StardewModdingAPI;
using StardewValley;

namespace MultiSaveCheckpoint.Services;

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

    public void StripKnownQuickSaveIncompatibleLocations()
    {
        this.RestoreStrippedLocations();

        List<string> strippedReasons = new();

        for (int i = Game1.locations.Count - 1; i >= 0; i--)
        {
            GameLocation location = Game1.locations[i];
            string? fullName = location.GetType().FullName;
            string nameOrUnique = location.NameOrUniqueName;

            bool isDeepWoodsMaxHouse = string.Equals(fullName, ModConstants.DeepWoodsMaxHouseTypeName, StringComparison.Ordinal);
            bool isEastScarpWarpRoom = string.Equals(nameOrUnique, ModConstants.EastScarpValkyrieWarpRoomName, StringComparison.Ordinal);

            if (!isDeepWoodsMaxHouse && !isEastScarpWarpRoom)
                continue;

            this.strippedLocations.Add(new RemovedLocationEntry(location, i));

            if (isDeepWoodsMaxHouse)
                strippedReasons.Add(ModConstants.DeepWoodsMaxHouseTypeName);

            if (isEastScarpWarpRoom)
                strippedReasons.Add(ModConstants.EastScarpValkyrieWarpRoomName);

            Game1.locations.RemoveAt(i);
        }

        if (this.strippedLocations.Count == 0)
            return;

        string joined = string.Join(", ", strippedReasons.Distinct().OrderBy(value => value));
        this.monitor.Log(
            $"Temporarily stripped {this.strippedLocations.Count} known QuickSave-incompatible location(s) before saving: {joined}",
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

        this.strippedLocations.Clear();
    }
}
