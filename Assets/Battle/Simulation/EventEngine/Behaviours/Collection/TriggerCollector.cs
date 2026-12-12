using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Content.Blobs;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Stats;
using Archeus.Content.Registries;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public static class TriggerCollector
    {
        public static void CollectFromEntity(
            Entity entity,
            DynamicBuffer<BehaviourReference> behaviours,
            ref BattleContext ctx,
            in BattleEvent evt,
            uint currentFrameID,
            BattleEventPhase phase,
            ref NativeList<BehaviourExecutionRequest> results
        )
        {
            if (SuppressedReaction.Matches(ctx.Entities, entity, evt.Type, phase))
                return;
            if (
                evt.Scope == BattleEventScope.Targeted
                && entity != evt.Source
                && entity != evt.Target
            )
            {
                return;
            }

            if (!ctx.CardRuntimeIDLookup.HasComponent(entity))
                return;
            uint ownerID = ctx.CardRuntimeIDLookup[entity].Value;
            ref ContentBlobRegistry registry = ref ctx.BattleRegistryReference.Value;

            for (int i = 0; i < behaviours.Length; i++)
            {
                var instance = behaviours[i];
                int order = BehaviourRegistration.Order(in instance, i);
                int behaviourIndex = instance.BehaviourIndex;
                if ((uint)behaviourIndex >= (uint)registry.Behaviours.Length
                    || !BehaviourRegistration.MatchesActivation(in instance, ownerID, order, in evt))
                    continue;
                if (evt.Type == BattleEventType.BehaviourExpired
                    && evt.BehaviourInstanceID != BehaviourRegistration.Identity(ownerID, order))
                    continue;
                ref BehaviourDefinitionBlob behaviour = ref registry.Behaviours[behaviourIndex];

                CollectFromBehaviour(
                    entity,
                    order,
                    ownerID,
                    in instance,
                    behaviourIndex,
                    ref behaviour,
                    ref ctx,
                    in evt,
                    currentFrameID,
                    phase,
                    ref results
                );
            }
        }

        private static void CollectFromBehaviour(
            Entity entity,
            int registrationIndex, uint ownerID, in BehaviourReference instance,
            int behaviourIndex,
            ref BehaviourDefinitionBlob behaviour,
            ref BattleContext ctx,
            in BattleEvent evt,
            uint currentFrameID,
            BattleEventPhase phase,
            ref NativeList<BehaviourExecutionRequest> results
        )
        {
            for (int triggerIndex = 0; triggerIndex < behaviour.Triggers.Length; triggerIndex++)
            {
                ref BehaviourTriggerBlob trigger = ref behaviour.Triggers[triggerIndex];

                if (!IsMatchingTrigger(ref trigger, in evt, phase))
                {
                    continue;
                }

                if (!MatchesOwnerType(entity, trigger.OwnerType, in evt)
                    || !BehaviourRegistration.MatchesLifecycle(ctx.Entities, entity, trigger.OwnerLifecycle, in evt))
                {
                    continue;
                }

                if (!BehaviourConditionEvaluator.Evaluate(entity, evt, ref ctx, ref trigger, behaviour.ID, registrationIndex))
                {
                    continue;
                }

                ushort executionGeneration;

                switch (phase)
                {
                    // Interceptors remain within the current
                    // causal generation.
                    case BattleEventPhase.Interception:
                    case BattleEventPhase.PreResolution:
                    {
                        executionGeneration = evt.StructuralData.Generation;

                        break;
                    }

                    // Reactions are consequences and therefore
                    // execute in the next causal generation.
                    case BattleEventPhase.PostResolution:
                    {
                        executionGeneration = checked((ushort)(evt.StructuralData.Generation + 1));

                        break;
                    }

                    // Trigger collection should never be performed
                    // during Resolution.
                    default:
                    {
                        continue;
                    }
                }

                EventEmissionContext emissionContext = new EventEmissionContext
                {
                    StructuralData = new EventStructuralData
                    {
                        GroupID = evt.StructuralData.GroupID,
                        Generation = executionGeneration,
                        ParentFrameID = currentFrameID,
                    },
                    ActionData = evt.ActionData,
                    ExecutionData = evt.ExecutionData,
                    Validity = evt.Validity,
                    CurrentFrameID = currentFrameID,
                };

                emissionContext.ExecutionOwner = entity;
                emissionContext.AllowDeadExecution = trigger.OwnerLifecycle != OwnerLifecycleRequirement.Alive;
                emissionContext.BehaviourInstanceID = BehaviourRegistration.Identity(ownerID, registrationIndex);
                emissionContext.OriginInstanceID = instance.Origin.InstanceID;
                bool defer = phase == BattleEventPhase.PostResolution
                    && (trigger.Timing == ReactionTiming.AfterExecution || (trigger.Timing == ReactionTiming.Default
                        && !IsOperationSettlement(evt.Type)));
                results.Add(
                    new BehaviourExecutionRequest
                    {
                        Phase = phase,
                        Initiative = phase == BattleEventPhase.Interception && ctx.StatsLookup.HasComponent(entity)
                            ? StatResolver.Resolve(entity, StatType.Initiative, ref ctx) : 0f,
                        BehaviourIndex = behaviourIndex,

                        TriggerIndex = triggerIndex,

                        Priority = trigger.Priority,

                        RegistrationIndex = registrationIndex,
                        RegistrationRevision = instance.Revision,
                        WaitForBoundary = defer ? evt.ExecutionData.BoundaryID : 0,

                        Owner = entity,
                        OwnerRuntimeID = ownerID,

                        Source = evt.Source,

                        Target = evt.Target,

                        EmissionContext = emissionContext,
                    }
                );
            }
        }

        private static bool IsOperationSettlement(BattleEventType type) => type is
            BattleEventType.DamageRequested or BattleEventType.DamageConfirmed or BattleEventType.DamageCalculated
            or BattleEventType.DamageMitigated or BattleEventType.DamageFinalised or BattleEventType.DamageResolved
            or BattleEventType.EffectApplicationRequested or BattleEventType.EffectApplicationResolved
            or BattleEventType.HealingRequested or BattleEventType.RevivalRequested or BattleEventType.RevivalResolved
            or BattleEventType.DeathRequested or BattleEventType.DeathResolved or BattleEventType.InterruptionOccurred
            or BattleEventType.ActionAttemptStarted;

        private static bool IsMatchingTrigger(
            ref BehaviourTriggerBlob trigger,
            in BattleEvent evt,
            BattleEventPhase phase
        )
        {
            return trigger.EventType == evt.Type && trigger.Phase == phase;
        }

        private static bool MatchesOwnerType(
            Entity owner,
            TriggerOwnerType ownerType,
            in BattleEvent evt
        )
        {
            switch (ownerType)
            {
                case TriggerOwnerType.Source:
                    return owner == evt.Source;

                case TriggerOwnerType.Target:
                    return owner == evt.Target;

                case TriggerOwnerType.Any:
                    return true;

                default:
                    return false;
            }
        }
    }
}
