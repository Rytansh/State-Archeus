using Archeus.Battle.Events.Context;
using Archeus.Battle.VM.Execution;

namespace Archeus.Battle.Events.Payloads
{
    public struct LifecyclePayload
    {
        public uint CharacterID;
        public uint ResponsibleCharacterID;
        public uint ResponsibleCardID;
        public uint CausalSourceID;
        public uint DeathOrdinal;
        public uint CausingOperationID;
        public EventActionData CausingAction;
        public ulong BehaviourInstanceID;
        public GameplayProvider ResponsibleProvider;
        public float Health;
        public bool HealthIsFraction;
    }
}
