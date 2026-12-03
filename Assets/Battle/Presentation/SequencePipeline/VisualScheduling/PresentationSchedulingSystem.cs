using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.Plans;
using Archeus.Battle.Presentation.State;
using Archeus.Core.Debugging;
using Unity.Entities;

namespace Archeus.Battle.Systems.Presentation
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(BattlePresentationGroup))]
    [UpdateAfter(typeof(PresentationPlanCompilerSystem))]
    public partial class PresentationSchedulingSystem : SystemBase
    {
        private Entity currentPlanEntity;

        protected override void OnCreate()
        {
            currentPlanEntity = Entity.Null;
        }

        protected override void OnUpdate()
        {
            if (currentPlanEntity != Entity.Null)
            {
                if (!EntityManager.Exists(currentPlanEntity))
                {
                    currentPlanEntity = Entity.Null;
                }
                else
                {
                    PresentationPlanPlaybackState state =
                        EntityManager.GetComponentData<PresentationPlanPlaybackState>(
                            currentPlanEntity
                        );

                    switch (state.Status)
                    {
                        case PresentationPlanStatus.Running:
                        {
                            return;
                        }

                        case PresentationPlanStatus.Completed:
                        {
                            FinishCurrentPlan(success: true);
                            break;
                        }

                        case PresentationPlanStatus.Failed:
                        {
                            return;
                        }
                    }
                }
            }

            Entity nextPlanEntity = FindNextReadyPlan();

            if (ProcessEarlierBoundaryOrWait(nextPlanEntity))
            {
                return;
            }

            if (nextPlanEntity == Entity.Null)
            {
                return;
            }

            StartPlan(nextPlanEntity);
        }

        private Entity FindNextReadyPlan()
        {
            Entity bestEntity = Entity.Null;

            ulong bestSequence = ulong.MaxValue;

            foreach (
                var (state, entity) in SystemAPI
                    .Query<RefRO<PresentationPlanPlaybackState>>()
                    .WithEntityAccess()
            )
            {
                if (state.ValueRO.Status != PresentationPlanStatus.Ready)
                {
                    continue;
                }

                PresentationExecutionPlanReference planReference =
                    EntityManager.GetComponentObject<PresentationExecutionPlanReference>(entity);

                PresentationExecutionPlan plan = planReference.Plan;

                if (plan.FirstSequence >= bestSequence)
                {
                    continue;
                }

                bestSequence = plan.FirstSequence;

                bestEntity = entity;
            }

            return bestEntity;
        }

        private bool ProcessEarlierBoundaryOrWait(Entity nextPlan)
        {
            ulong planSequence = ulong.MaxValue;

            if (nextPlan != Entity.Null)
            {
                var plan = EntityManager
                    .GetComponentObject<PresentationExecutionPlanReference>(nextPlan)
                    .Plan;

                planSequence = plan.FirstSequence;
            }

            Entity boundaryEntity = Entity.Null;
            PresentationPhaseBoundary boundary = default;

            ulong boundarySequence = ulong.MaxValue;

            foreach (
                var (candidate, entity) in SystemAPI
                    .Query<RefRO<PresentationPhaseBoundary>>()
                    .WithEntityAccess()
            )
            {
                if (candidate.ValueRO.Sequence >= boundarySequence)
                    continue;

                boundary = candidate.ValueRO;
                boundaryEntity = entity;
                boundarySequence = boundary.Sequence;
            }

            ulong nextSequence = System.Math.Min(planSequence, boundarySequence);

            // An earlier action may still be awaiting assembly
            // completion or compilation.
            foreach (
                var packet in SystemAPI
                    .Query<RefRO<PresentationActionPacket>>()
                    .WithNone<PresentationPacketCompiledTag>()
            )
            {
                if (packet.ValueRO.FirstSequence < nextSequence)
                    return true;
            }

            // The next action precedes the phase boundary.
            if (boundaryEntity == Entity.Null || planSequence < boundarySequence)
            {
                return false;
            }

            using var query = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<BattlePresentationState>(),
                ComponentType.ReadWrite<BattleVisibleState>()
            );

            if (query.CalculateEntityCount() != 1)
                return true;

            Entity battleEntity = query.GetSingletonEntity();

            var visible = EntityManager.GetComponentData<BattleVisibleState>(battleEntity);

            // Ignore boundaries from another battle or older epochs.
            if (
                visible.State.BattleRuntimeID == boundary.VisibleState.State.BattleRuntimeID
                && boundary.VisibleState.PhaseEpoch > visible.PhaseEpoch
            )
            {
                EntityManager.SetComponentData(battleEntity, boundary.VisibleState);

                var state = boundary.VisibleState.State;

                Logging.Info(
                    LogCategory.Presentation,
                    $"[VISIBLE PHASE] "
                        + $"Sequence={boundary.Sequence} | "
                        + $"Turn={state.TurnNumber} | "
                        + $"Phase={state.Phase} | "
                        + $"Side={state.ActiveSide} | "
                        + $"Epoch={boundary.VisibleState.PhaseEpoch}"
                );
            }

            EntityManager.DestroyEntity(boundaryEntity);

            // Resume scheduling during the next update.
            return true;
        }

        private void StartPlan(Entity planEntity)
        {
            PresentationPlanPlaybackState state =
                EntityManager.GetComponentData<PresentationPlanPlaybackState>(planEntity);

            state.Status = PresentationPlanStatus.Running;

            EntityManager.SetComponentData(planEntity, state);

            currentPlanEntity = planEntity;

            PresentationExecutionPlanReference planReference =
                EntityManager.GetComponentObject<PresentationExecutionPlanReference>(planEntity);
        }

        private void FinishCurrentPlan(bool success)
        {
            PresentationExecutionPlanReference planReference =
                EntityManager.GetComponentObject<PresentationExecutionPlanReference>(
                    currentPlanEntity
                );

            EntityManager.DestroyEntity(currentPlanEntity);
            currentPlanEntity = Entity.Null;
        }
    }
}
