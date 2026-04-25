namespace MultiSaveCheckpointQuickSaveEdition.Models;

internal sealed record VanillaSaveBackup(
    string VanillaDataPath,
    string VanillaInfoPath,
    string VanillaDataBackupPath,
    string VanillaInfoBackupPath,
    bool HadVanillaData,
    bool HadVanillaInfo
);
