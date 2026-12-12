using Unity.Entities;
using Archeus.Battle.VM.Execution;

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
        // A permission belongs to the execution owner and the death that authorized it.
        public uint DeathAuthorizationOrdinal;
        public Entity CausalSource;
        public BehaviourProvenance OriginatingBehaviour;
        public GameplayProvider ExecutionProvider;
    }
}
