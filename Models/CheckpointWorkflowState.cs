namespace MultiSaveCheckpoint.Models;

internal enum CheckpointWorkflowState
{
    Idle,
    WaitingForQuickSave,
    CreatingMultiSaveBackup
}
