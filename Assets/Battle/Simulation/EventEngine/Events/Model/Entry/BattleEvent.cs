using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Payloads;
using Unity.Entities;
using Archeus.Battle.VM.Execution;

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
        // A permission belongs to the execution owner and the death that authorized it.
        public uint DeathAuthorizationOrdinal;
        public Entity CausalSource;
        public BehaviourProvenance OriginatingBehaviour;
        // Retirement may address a registration without representing an operation it produced.
        public ulong TerminalBehaviourInstanceID;
        // Provider is the subject of this event. ExecutionProvider granted the invocation
        // that produced it, and can be different (for instance when one effect applies another).
        public GameplayProvider Provider;
        public GameplayProvider ExecutionProvider;
    }
}
