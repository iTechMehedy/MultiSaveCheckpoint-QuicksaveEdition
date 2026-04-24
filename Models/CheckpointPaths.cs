using System.IO;

namespace MultiSaveCheckpointQuicksaveEdition.Models;

internal sealed record CheckpointPaths(
    string SaveFolderName,
    string SaveDirectoryPath,
    string QuickSaveDataPath,
    string QuickSaveInfoPath,
    string VanillaDataPath,
    string VanillaInfoPath,
    string LiveCheckpointMarkerPath
);
