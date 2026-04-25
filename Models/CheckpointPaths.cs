using System.IO;

namespace MultiSaveCheckpointQuickSaveEdition.Models;

internal sealed record CheckpointPaths(
    string SaveFolderName,
    string SaveDirectoryPath,
    string QuickSaveDataPath,
    string QuickSaveInfoPath,
    string VanillaDataPath,
    string VanillaInfoPath,
    string LiveCheckpointMarkerPath
);
