using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Resolvers;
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
                    && evt.TerminalBehaviourInstanceID != BehaviourRegistration.Identity(ownerID, order))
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
            bool indexed = behaviour.Dispatch.Length != 0;
            int start = 0;
            int count = behaviour.Triggers.Length;
            if (indexed && !TryFindDispatch(ref behaviour, in evt, phase, out start, out count))
                return;
            for (int i = start; i < start + count; i++)
            {
                int triggerIndex = indexed ? behaviour.DispatchTriggerIndices[i] : i;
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

                if (!BehaviourConditionEvaluator.Evaluate(entity, in evt, ref ctx, ref trigger, behaviour.ID, ownerID,
                    registrationIndex, in instance))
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
                emissionContext.CausalSource = evt.Source;
                emissionContext.OriginatingBehaviour = new BehaviourProvenance
                {
                    InstanceID = BehaviourRegistration.Identity(ownerID, registrationIndex),
                    DefinitionID = behaviour.ID,
                    TriggerIndex = triggerIndex,
                };
                emissionContext.ExecutionProvider = instance.Provider;
                bool defer = IsDeferred(ref trigger, evt.Type);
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
                        OwnerDeathOrdinal = CharacterLifecycle.DeathOrdinal(ctx.Entities, entity),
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

        private static bool TryFindDispatch(ref BehaviourDefinitionBlob behaviour, in BattleEvent evt,
            BattleEventPhase phase, out int start, out int count)
        {
            int key = BehaviourTriggerRange.EventKey(evt.Type, phase);
            int first = 0;
            int last = behaviour.Dispatch.Length - 1;
            while (first <= last)
            {
                int mid = first + ((last - first) >> 1);
                var range = behaviour.Dispatch[mid];
                if (range.Key == key)
                {
                    start = range.Start;
                    count = range.Count;
                    return true;
                }
                if (range.Key < key)
                    first = mid + 1;
                else
                    last = mid - 1;
            }
            start = count = 0;
            return false;
        }

        internal static bool IsDeferred(ref BehaviourTriggerBlob trigger, BattleEventType type) =>
            IsDeferred(trigger.Phase, trigger.Timing, type);

        internal static bool IsDeferred(BattleEventPhase phase, ReactionTiming timing, BattleEventType type) =>
            phase == BattleEventPhase.PostResolution && type != BattleEventType.ActionCompleted
            && (timing == ReactionTiming.AfterExecution
                || (timing == ReactionTiming.Default && !IsOperationSettlement(type)));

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
