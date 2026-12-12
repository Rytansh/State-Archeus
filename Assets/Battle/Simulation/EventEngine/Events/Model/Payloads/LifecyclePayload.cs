using Archeus.Battle.Events.Context;

namespace Archeus.Battle.Events.Payloads
{
    public struct LifecyclePayload
    {
        public uint CharacterID;
        public uint ResponsibleCharacterID;
        public uint DeathOrdinal;
        public uint CausingOperationID;
        public EventActionData CausingAction;
        public ulong BehaviourInstanceID;
        public ulong OriginInstanceID;
        public float Health;
        public bool HealthIsFraction;
    }
}
