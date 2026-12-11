namespace Archeus.Battle.Events.Context
{
    public struct EventExecutionData
    {
        public const uint InvalidOperationID = 0;

        public uint OperationID;
        // Additional scheduling dependency for a committed interruption outcome.
        public uint SettlesOperationID;

        public bool HasSettlement(uint operationID) =>
            operationID != InvalidOperationID && (OperationID == operationID || SettlesOperationID == operationID);

        public bool HasOperation => OperationID != InvalidOperationID;
    }
}
