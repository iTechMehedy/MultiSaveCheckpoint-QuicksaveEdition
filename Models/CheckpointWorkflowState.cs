namespace MultiSaveCheckpointQuicksaveEdition.Models;

internal enum CheckpointWorkflowState
{
    Idle,
    WaitingForQuickSave,
    SyncingQuickSaveIntoVanillaSlot,
    CreatingMultiSaveBackup
}
