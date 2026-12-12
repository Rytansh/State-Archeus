using Unity.Collections;
using Archeus.Battle.Data.VM;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public struct AbilityExecutionFrame
    {
        public Entity BehaviourOwner;
        public Entity Source;
        public Entity Target;
        public Entity GameplaySource;
        public FixedList512Bytes<Entity> Targets;

        public int ProgramIndex;
        public int InstructionPointer;
        public FixedList512Bytes<GameplayValue> Stack;
        public int StepsExecuted;
        public uint LastOperationID;
        public bool Faulted;
        public Entity InheritedSource;
        public FixedList64Bytes<float> LocalMemory;
        public FixedList512Bytes<GameplayValue> InvocationMemory;
        public Archeus.Battle.Data.Events.BattleEventPhase Phase;
        public int ControlPriority;
        public uint ControlOwnerID;
        public int ControlRegistration;
        public int ControlTrigger;
    }
}
