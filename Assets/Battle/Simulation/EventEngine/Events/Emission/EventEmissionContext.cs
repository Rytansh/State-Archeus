using Unity.Entities;

namespace Archeus.Battle.Events.Context
{
    public struct EventEmissionContext
    {
        public EventStructuralData StructuralData;
        public EventActionData ActionData;
        public EventExecutionData ExecutionData;
        public CausalScope Validity;
        public uint CurrentFrameID;
        public Entity ExecutionOwner;
        public bool AllowDeadExecution;
        public ulong BehaviourInstanceID;
        public ulong OriginInstanceID;
    }
}
