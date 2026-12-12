using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Scheduling;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Systems.Turnflow
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(TurnEndGroup))]
    public partial struct TurnEndSystem : ISystem
    {
        public void OnUpdate(ref SystemState state)
        {
            EntityCommandBuffer ecb = new EntityCommandBuffer(Allocator.Temp);

            foreach (
                var (battleState, battle) in SystemAPI
                    .Query<RefRO<BattleState>>()
                    .WithAll<BattleTag>()
                    .WithNone<BattleTurnEndCompleteTag>()
                    .WithEntityAccess()
            )
            {
                if (battleState.ValueRO.Phase != BattlePhase.TurnEnd)
                    continue;
                if (
                    Archeus.Battle.Systems.Setup.BattlePhaseTransitionSystem.ShouldSkip(
                        state.EntityManager,
                        battle,
                        BattlePhase.TurnEnd
                    )
                )
                    continue;
                if (
                    !ActionQueueService.TryActive(
                        state.EntityManager,
                        battle,
                        out _,
                        out var context
                    )
                    || context.ExecutionType != AttackingStageExecutionType.NormalTurn
                )
                    continue;

                DynamicBuffer<BattleEvent> eventBuffer = SystemAPI.GetBuffer<BattleEvent>(battle);
                RefRW<BattleEventGroupIDCounter> groupCounter =
                    SystemAPI.GetComponentRW<BattleEventGroupIDCounter>(battle);

                BattleEventEmitter.EmitOriginEvent(
                    new BattleEvent
                    {
                        Type = BattleEventType.TurnEnded,
                        Scope = BattleEventScope.Global,
                        Source = battle,
                        Target = Entity.Null,
                        Payload = new EventPayload
                        {
                            Flow = new FlowPayload
                            {
                                HasTurn = true,
                                Turn = state.EntityManager.GetComponentData<TurnCounter>(battle).CurrentTurn,
                                TurnSide = state.EntityManager.GetComponentData<BattleSideAssignment>(context.ActingPlayer).Side,
                            },
                        },
                    },
                    ref eventBuffer,
                    groupCounter
                );

                ecb.AddComponent<BattleTurnEndCompleteTag>(battle);
                ecb.AddComponent<EffectDurationsProcessingTag>(battle);
                Logging.Info(LogCategory.Combat, "Ending turn.");
            }

            ecb.Playback(state.EntityManager);
            ecb.Dispose();
        }
    }
}
