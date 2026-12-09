using System;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.Plans;
using Archeus.Battle.Presentation.State;
using Archeus.Core.Debugging;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Systems.Presentation
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(BattlePresentationGroup))]
    [UpdateAfter(typeof(PresentationPlanCompilerSystem))]
    public partial class PresentationSchedulingSystem : SystemBase
    {
        private Entity currentPlanEntity;
        private ulong? failedRevision;
        private ulong? heldRevision;
        private float holdUntil;
        private const float InterruptedRowSeconds = 0.3f;

        protected override void OnUpdate()
        {
            if (currentPlanEntity != Entity.Null)
            {
                if (!EntityManager.Exists(currentPlanEntity))
                    currentPlanEntity = Entity.Null;
                else
                {
                    var state = EntityManager.GetComponentData<PresentationPlanPlaybackState>(currentPlanEntity);
                    if (state.Status == PresentationPlanStatus.Completed)
                    {
                        EntityManager.DestroyEntity(currentPlanEntity);
                        currentPlanEntity = Entity.Null;
                    }
                    else
                        return; // Running or failed: never advance past unfinished playback.
                }
            }

            // This creates the managed mirror, if necessary, before opening any ECS queries.
            var mirror = ActionOrderMirrorAccess.Get(EntityManager);
            var visible = mirror.Visible;
            if (failedRevision == visible.Revision || visible.SchedulerFailed)
                return;
            failedRevision = null;
            if (heldRevision == visible.Revision && UnityEngine.Time.unscaledTime < holdUntil)
                return;
            heldRevision = null;

            using var battleQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<BattlePresentationState>(),
                ComponentType.ReadWrite<BattleVisibleState>());
            if (battleQuery.CalculateEntityCount() != 1)
                return;
            Entity battleEntity = battleQuery.GetSingletonEntity();
            ulong battleID = EntityManager.GetComponentData<BattlePresentationState>(battleEntity).BattleRuntimeID;

            // Consume all immediately available work up to a playback/interrupt barrier.
            // In particular, a seed's items and its phase boundary are not split over frames.
            while (true)
            {
                // In a single-battle presentation world, foreign facts cannot advance this battle.
                while (mirror.PendingVisualTransitions.Count != 0 &&
                       mirror.PendingVisualTransitions.Peek().FactMetadata.BattleRuntimeID != battleID)
                    mirror.PendingVisualTransitions.Dequeue();

                Entity nextPlan = FindNextReadyPlan(battleID, out ulong planSequence);
                Entity nextBoundary = FindNextBoundary(battleID, out var boundary, out ulong boundarySequence);
                ulong transitionSequence = mirror.PendingVisualTransitions.Count == 0
                    ? ulong.MaxValue : mirror.PendingVisualTransitions.Peek().FactMetadata.Sequence;
                ulong nextSequence = Math.Min(transitionSequence, Math.Min(planSequence, boundarySequence));
                if (nextSequence == ulong.MaxValue || HasEarlierUncompiledPacket(battleID, nextSequence))
                    return;

                if (transitionSequence == nextSequence)
                {
                    var fact = mirror.PendingVisualTransitions.Peek();
                    try
                    {
                        visible.Apply(fact);
                    }
                    catch (Exception exception)
                    {
                        // Fail closed, retain the offending fact, and log once until lifecycle reset.
                        failedRevision = visible.Revision;
                        Logging.Error(LogCategory.Presentation,
                            $"[VISIBLE ORDER] Battle={battleID} Sequence={transitionSequence}: {exception}");
                        return;
                    }
                    mirror.PendingVisualTransitions.Dequeue();
                    if (visible.SchedulerFailed)
                        return;
                    var kind = fact.FactPayload.Scheduler.Kind;
                    if (kind == SchedulerFactKind.Interrupted || kind == SchedulerFactKind.Cancelled)
                    {
                        heldRevision = visible.Revision;
                        holdUntil = UnityEngine.Time.unscaledTime + InterruptedRowSeconds;
                        return;
                    }
                    continue;
                }

                if (boundarySequence == nextSequence)
                {
                    var old = EntityManager.GetComponentData<BattleVisibleState>(battleEntity);
                    if (boundary.VisibleState.PhaseEpoch > old.PhaseEpoch)
                    {
                        EntityManager.SetComponentData(battleEntity, boundary.VisibleState);
                        var state = boundary.VisibleState.State;
                        Logging.Info(LogCategory.Presentation,
                            $"[VISIBLE PHASE] Sequence={boundary.Sequence} | Turn={state.TurnNumber} | " +
                            $"Phase={state.Phase} | Side={state.ActiveSide} | Epoch={boundary.VisibleState.PhaseEpoch}");
                    }
                    EntityManager.DestroyEntity(nextBoundary);
                    // Publish one phase boundary per update, as in the existing scheduler.
                    // Root activation is published immediately after its TurnStart boundary;
                    // consume it on the following update.
                    return;
                }

                var playback = EntityManager.GetComponentData<PresentationPlanPlaybackState>(nextPlan);
                playback.Status = PresentationPlanStatus.Running;
                EntityManager.SetComponentData(nextPlan, playback);
                currentPlanEntity = nextPlan;
                return;
            }
        }

        private Entity FindNextReadyPlan(ulong battleID, out ulong sequence)
        {
            Entity best = Entity.Null;
            sequence = ulong.MaxValue;
            foreach (var (state, entity) in SystemAPI.Query<RefRO<PresentationPlanPlaybackState>>().WithEntityAccess())
            {
                if (state.ValueRO.Status != PresentationPlanStatus.Ready)
                    continue;
                var plan = EntityManager.GetComponentObject<PresentationExecutionPlanReference>(entity).Plan;
                if (plan.BattleRuntimeID != battleID || plan.FirstSequence >= sequence)
                    continue;
                best = entity;
                sequence = plan.FirstSequence;
            }
            return best;
        }

        private Entity FindNextBoundary(ulong battleID, out PresentationPhaseBoundary boundary, out ulong sequence)
        {
            Entity best = Entity.Null;
            boundary = default;
            sequence = ulong.MaxValue;
            foreach (var (candidate, entity) in SystemAPI.Query<RefRO<PresentationPhaseBoundary>>().WithEntityAccess())
            {
                var value = candidate.ValueRO;
                if (value.VisibleState.State.BattleRuntimeID != battleID || value.Sequence >= sequence)
                    continue;
                best = entity;
                boundary = value;
                sequence = value.Sequence;
            }
            return best;
        }

        private bool HasEarlierUncompiledPacket(ulong battleID, ulong sequence)
        {
            foreach (var packet in SystemAPI.Query<RefRO<PresentationActionPacket>>().WithNone<PresentationPacketCompiledTag>())
                if (packet.ValueRO.BattleRuntimeID == battleID && packet.ValueRO.FirstSequence < sequence)
                    return true;
            return false;
        }
    }
}
