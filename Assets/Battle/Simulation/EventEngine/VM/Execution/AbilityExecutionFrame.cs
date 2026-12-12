using Unity.Collections;
using Archeus.Battle.Data.VM;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    // Values use eight payload bytes and one tag. Packing the two columns preserves
    // the historical 15-stack-operand bound without per-value alignment padding.
    public struct GameplayOperandStack
    {
        private FixedList128Bytes<ulong> values;
        private FixedList32Bytes<byte> tags;

        public int Length => values.Length;
        public int Capacity => values.Capacity;
        public GameplayValue this[int index] => GameplayValue.FromBits((GameplayValueType)tags[index], values[index]);

        public void Add(GameplayValue value)
        {
            values.Add(value.ID);
            tags.Add((byte)value.Type);
        }

        public void RemoveAt(int index)
        {
            values.RemoveAt(index);
            tags.RemoveAt(index);
        }
    }

    public struct AbilityExecutionFrame
    {
        public Entity BehaviourOwner;
        public Entity Source;
        public Entity Target;
        public Entity GameplaySource;
        public uint DeathAuthorizationOrdinal;
        public FixedList512Bytes<Entity> Targets;

        public int ProgramIndex;
        public int InstructionPointer;
        public GameplayOperandStack Stack;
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
