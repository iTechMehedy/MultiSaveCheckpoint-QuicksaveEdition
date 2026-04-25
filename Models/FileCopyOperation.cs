namespace MultiSaveCheckpointQuickSaveEdition.Models;

internal sealed record FileCopyOperation(
    string SourcePath,
    string DestinationPath,
    bool Overwrite,
    string Description
);
