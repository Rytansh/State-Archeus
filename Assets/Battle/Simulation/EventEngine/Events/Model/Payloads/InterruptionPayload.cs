using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Unity.Entities;

namespace Archeus.Battle.Events.Payloads
{
    public struct InterceptionOrigin
    {
        public uint InterruptedFrameID;
        public uint OwnerRuntimeID;
        public uint BehaviourID;
        public int RegistrationIndex;
        public int TriggerIndex;

        // Set on an action queued by another trigger of the winning behaviour.
        public int ResponseTriggerIndex;

        public bool IsSet => InterruptedFrameID != 0;
    }

    public struct InterruptionPayload
    {
        public InterceptionOrigin Origin;
        public BattleEventType InterruptedType;
        public uint OperationID;
        public Entity OriginalSource;
        public Entity OriginalActionSource;
        public Entity OriginalActionTarget;
        public EventActionData OriginalAction;
    }
}
