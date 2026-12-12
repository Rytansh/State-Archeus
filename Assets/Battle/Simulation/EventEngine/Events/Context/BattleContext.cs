using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Components.Stats;
using Archeus.Content.Registries;
using Unity.Entities;
using Unity.Collections;
using Archeus.Battle.Runtime;

namespace Archeus.Battle.Events.Context
{
    public struct BattleContext
    {
        public Entity Battle;
        public ulong BattleID;

        // Battle-owned event resources
        public DynamicBuffer<ChainedBattleEvent> ChainedEventQueue;
        public DynamicBuffer<ActionExecutionState> ActionExecutionStates;
        public RefRW<BattleOperationIDCounter> OperationCounter;
        public DynamicBuffer<CausalScopeRecord> CausalScopes;
        public DynamicBuffer<BehaviourExecutionRequest> ExecutionRequests;
        public EntityManager Entities;
        public ExecutionWork Work;
        public NativeParallelHashMap<ulong, uint> SuspendedBehaviours;
        public NativeParallelHashMap<uint, Entity> CharacterReferences;
        public NativeList<BattleEvent> DeathCandidates;
        public NativeList<BattleEvent> DeathNotifications;
        public NativeList<Entity> DeceasedOwners;
        public NativeList<ActionTargetTotals> ActionTotals;
        public OperationResults OperationResults;

        // Battle-owned presentation resources
        public DynamicBuffer<PresentationFact> PresentationFactQueue;
        public RefRW<PresentationSequenceCounter> PresentationSequenceCounter;

        // Entity-indexed runtime data
        public ComponentLookup<CharacterRuntimeStatBaseline> StatsLookup;
        public ComponentLookup<CurrentHealth> HealthLookup;
        public ComponentLookup<BattleSideAssignment> TeamLookup;
        public ComponentLookup<CardRuntimeID> CardRuntimeIDLookup;
        public BufferLookup<ActiveEffect> EffectLookup;
        public ComponentLookup<BattleRNG> RNGLookup;
        public BlobAssetReference<ContentBlobRegistry> BattleRegistryReference;
    }
}
