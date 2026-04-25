namespace MultiSaveCheckpointQuickSaveEdition.Models;

internal sealed class QuickSaveSyncJob
{
    public QuickSaveSyncJob(
        CheckpointPaths paths,
        VanillaSaveBackup backup,
        string tempDataPath,
        string tempInfoPath,
        IReadOnlyList<FileCopyOperation> operations,
        int vanillaReplacementStartIndex,
        int maxAttempts,
        TimeSpan retryDelay)
    {
        this.Paths = paths;
        this.Backup = backup;
        this.TempDataPath = tempDataPath;
        this.TempInfoPath = tempInfoPath;
        this.Operations = operations;
        this.VanillaReplacementStartIndex = vanillaReplacementStartIndex;
        this.MaxAttempts = maxAttempts;
        this.RetryDelay = retryDelay;
    }

    public CheckpointPaths Paths { get; }
    public VanillaSaveBackup Backup { get; }
    public string TempDataPath { get; }
    public string TempInfoPath { get; }
    public IReadOnlyList<FileCopyOperation> Operations { get; }
    public int VanillaReplacementStartIndex { get; }
    public int MaxAttempts { get; }
    public TimeSpan RetryDelay { get; }

    public int OperationIndex { get; set; }
    public int CurrentAttempt { get; set; }
    public DateTime NextAttemptUtc { get; set; } = DateTime.MinValue;

    public FileCopyOperation CurrentOperation => this.Operations[this.OperationIndex];
    public bool IsComplete => this.OperationIndex >= this.Operations.Count;
    public bool HasStartedVanillaReplacement => this.OperationIndex >= this.VanillaReplacementStartIndex;
}
