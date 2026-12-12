using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Events.Context;
using Archeus.Content.Registries;
using Unity.Entities;
using Unity.Collections;
using Archeus.Battle.Runtime;

namespace Archeus.Battle.VM.Execution
{
    public struct AbilityExecutionContext
    {
        public DynamicBuffer<ChainedBattleEvent> ChainedEventQueue;
        public ComponentLookup<CharacterRuntimeStatBaseline> CharacterStatsLookup;
        public DynamicBuffer<ActionExecutionState> ActionExecutionStates;
        public RefRW<BattleOperationIDCounter> OperationCounter;
        public DynamicBuffer<CausalScopeRecord> CausalScopes;
        public ComponentLookup<BattleSideAssignment> TeamLookup;
        public ComponentLookup<CurrentHealth> CurrentHealthLookup;
        public BlobAssetReference<ContentBlobRegistry> ContentRegistry;
        public DynamicBuffer<BehaviourRuntimeState> StateBuffer;
        public int StateIndex;
        public GameplayMemoryStore Memory;
        public BehaviourReference MemoryInstance;
        public NativeList<ActionTargetTotals> ActionTotals;
        public OperationResults OperationResults;
        public NativeParallelHashMap<uint, Entity> CharacterReferences;
        public BufferLookup<ActiveEffect> EffectLookup;
        public EventEmissionContext EmissionContext;
        public EntityManager Entities;
        public Entity Battle;
    }
}
