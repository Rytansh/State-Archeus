using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Payloads;
using Unity.Entities;

namespace Archeus.Battle.Buffers.Events
{
    public struct BattleEvent : IBufferElementData
    {
        public BattleEventType Type;
        public BattleEventScope Scope;

        public Entity Source;
        public Entity Target;
        public EventPayload Payload;

        public EventStructuralData StructuralData;
        public EventActionData ActionData;
        public EventExecutionData ExecutionData;
        public CausalScope Validity;

        public Entity ExecutionOwner;
        public bool AllowDeadExecution;
        public ulong BehaviourInstanceID;
        public ulong OriginInstanceID;
    }
}
