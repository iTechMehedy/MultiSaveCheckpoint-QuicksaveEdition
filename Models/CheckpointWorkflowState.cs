namespace MultiSaveCheckpointQuickSaveEdition.Models;

internal enum CheckpointWorkflowState
{
    Idle,
    WaitingForQuickSave,
    SyncingQuickSaveIntoVanillaSlot,
    CreatingMultiSaveBackup
}
