using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Content.Lookup;
using Unity.Entities;
using Archeus.Battle.VM.Execution;

namespace Archeus.Content.Blobs
{
    public struct BehaviourDefinitionBlob : IHasID
    {
        public uint ID;
        public BlobArray<GameplayMemoryDeclaration> Memory;

        public uint GetID() => ID;

        public BlobArray<BehaviourTriggerBlob> Triggers;
    }

    public struct BehaviourTriggerBlob
    {
        public BattleEventType EventType;
        public BattleEventPhase Phase;
        public TriggerOwnerType OwnerType;
        public OwnerLifecycleRequirement OwnerLifecycle;
        public ReactionTiming Timing;
        public int VMProgramIndex;
        public BlobArray<EventConditionBlob> Conditions;
        public int Priority;
    }

    public struct EventConditionBlob
    {
        public ConditionType Type;
        public ConditionTarget Target;
        public float Value;
        public uint ReferenceID;
        public uint MemoryBinding;
        public uint MemoryVariable;
        public GameplayValueType MemoryType;
        public MemoryComparison MemoryComparison;
        public GameplayValue MemoryOperand;
    }
}
