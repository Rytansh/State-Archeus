namespace Archeus.Battle.Events.Context
{
    public struct EventExecutionData
    {
        public const uint InvalidOperationID = 0;

        public uint OperationID;
        // Drain-local identifiers. Stage snapshots occur after these execution boundaries settle.
        public uint BoundaryID;
        public uint DeathBatchID;
        // Additional scheduling dependency for a committed interruption outcome.
        public uint SettlesOperationID;

        public bool HasSettlement(uint operationID) =>
            operationID != InvalidOperationID && (OperationID == operationID || SettlesOperationID == operationID);

        public bool HasOperation => OperationID != InvalidOperationID;
    }
}
