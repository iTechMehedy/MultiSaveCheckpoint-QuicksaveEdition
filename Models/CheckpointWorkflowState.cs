namespace MultiSaveCheckpointQuicksaveEdition.Models;

internal enum CheckpointWorkflowState
{
    Idle,
    WaitingForQuickSave,
    CreatingMultiSaveBackup
}
