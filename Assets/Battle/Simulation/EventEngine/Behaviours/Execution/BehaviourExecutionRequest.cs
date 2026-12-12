using Archeus.Battle.Events.Context;
using Unity.Entities;
using Archeus.Battle.Data.Events;

namespace Archeus.Battle.Buffers.VM
{
    public struct BehaviourExecutionRequest : IBufferElementData
    {
        public int BehaviourIndex;
        public int TriggerIndex;
        public int Priority;
        public int RegistrationIndex;
        public uint RegistrationRevision;
        public uint OwnerDeathOrdinal;
        public bool IsActionProgram;
        public BattleEventPhase Phase;
        public float Initiative;
        public int ProgramIndex;
        public uint WaitForBoundary;

        public Entity Owner;
        public uint OwnerRuntimeID;
        public Entity Source;
        public Entity Target;

        public EventEmissionContext EmissionContext;
    }
}
