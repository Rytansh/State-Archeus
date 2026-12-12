using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Events.Context;
using Archeus.Content.Blobs;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public static class BehaviourConditionEvaluator
    {
        public static bool Evaluate(
            Entity conditionOwner,
            in BattleEvent tiedEvent,
            ref BattleContext ctx,
            ref BehaviourTriggerBlob trigger, uint behaviourID, uint ownerID, int registrationIndex, in BehaviourReference instance
        )
        {
            if (trigger.Conditions.Length == 0)
            {
                return true;
            }

            Logging.Info(LogCategory.VM, $"Checking {tiedEvent.Type} on {conditionOwner.Index}");
            for (int i = 0; i < trigger.Conditions.Length; i++)
            {
                ref EventConditionBlob condition = ref trigger.Conditions[i];

                bool result = EvaluateSingleCondition(
                    conditionOwner, behaviourID, ownerID, registrationIndex, in instance,
                    in condition, in tiedEvent, ref ctx, !TriggerCollector.IsDeferred(ref trigger, tiedEvent.Type)
                );
                Logging.Info(LogCategory.VM, $"Condition {condition.Type} → {result}");
                if (!result)
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool EvaluateLiveMemory(Entity owner, uint ownerID, int order,
            in BehaviourReference instance, in BattleEvent evt, ref BattleContext context, ref BehaviourTriggerBlob trigger)
        {
            for (int i = 0; i < trigger.Conditions.Length; i++)
            {
                ref var condition = ref trigger.Conditions[i];
                if (IsMemory(condition.Type) && !EvaluateMemory(owner, ownerID, order, in instance, in condition,
                    in evt, ref context, !TriggerCollector.IsDeferred(ref trigger, evt.Type)))
                    return false;
            }
            return true;
        }

        private static bool IsMemory(ConditionType type) => type is ConditionType.MemoryCompare
            or ConditionType.MemoryKeyCompare or ConditionType.MemoryHasKey or ConditionType.MemoryMissingKey;

        private static bool EvaluateMemory(Entity owner, uint ownerID, int order, in BehaviourReference instance,
            in EventConditionBlob condition, in BattleEvent evt, ref BattleContext context, bool useLiveAction)
        {
            var store = new GameplayMemoryStore(context.Entities, context.Battle);
            ulong scope = GameplayMemoryVm.ResolveScope(store, context.ActionExecutionStates, ownerID, order,
                in instance, condition.MemoryBinding, in evt, useLiveAction: useLiveAction);
            bool keyed = condition.Type != ConditionType.MemoryCompare;
            uint key = keyed ? ActionOrderPublication.RuntimeID(context.Entities, ResolveTargetEntity(owner, condition, evt)) : 0;
            if (!store.TryRead(scope, condition.MemoryVariable, condition.MemoryType, key, keyed, out var value, out bool exists))
                return false;
            return condition.Type switch
            {
                ConditionType.MemoryHasKey => exists,
                ConditionType.MemoryMissingKey => !exists,
                _ => value.TryCompare(condition.MemoryOperand, condition.MemoryComparison, out bool result) && result,
            };
        }

        private static bool EvaluateSingleCondition(
            Entity conditionOwner, uint behaviourID, uint ownerID, int registrationIndex, in BehaviourReference instance,
            in EventConditionBlob condition, in BattleEvent tiedEvent,
            ref BattleContext ctx, bool useLiveAction
        )
        {
            if (IsMemory(condition.Type))
                return EvaluateMemory(conditionOwner, ownerID, registrationIndex, in instance,
                    in condition, in tiedEvent, ref ctx, useLiveAction);
            switch (condition.Type)
            {
                case ConditionType.FromOwnOrigin:
                    return tiedEvent.Provider.IsSet && instance.Provider.Equals(tiedEvent.Provider);
                case ConditionType.FromOwnBehaviour:
                case ConditionType.FromOwnTrigger:
                case ConditionType.NotFromOwnBehaviour:
                case ConditionType.NotFromOwnTrigger:
                {
                    var source = tiedEvent.OriginatingBehaviour;
                    bool matches = source.IsSet && source.DefinitionID == behaviourID
                        && source.InstanceID == BehaviourRegistration.Identity(ownerID, registrationIndex);
                    if (condition.Type is ConditionType.FromOwnTrigger or ConditionType.NotFromOwnTrigger)
                        matches &= (uint)source.TriggerIndex == condition.ReferenceID;
                    return condition.Type is ConditionType.NotFromOwnTrigger or ConditionType.NotFromOwnBehaviour
                        ? !matches : matches;
                }
                case ConditionType.FromBehaviourDefinition:
                case ConditionType.NotFromBehaviourDefinition:
                {
                    var source = tiedEvent.OriginatingBehaviour;
                    bool matches = source.IsSet && source.DefinitionID == condition.ReferenceID;
                    return condition.Type == ConditionType.FromBehaviourDefinition ? matches : !matches;
                }
                case ConditionType.OwnerOnField:
                    return BattlefieldQueries.IsParticipant(ctx.Entities, conditionOwner, ctx.Battle);
                case ConditionType.ActiveTurnIsAlly:
                case ConditionType.ActiveTurnIsEnemy:
                    return (tiedEvent.Type is BattleEventType.TurnStarted or BattleEventType.TurnEnded)
                        && tiedEvent.Payload.Flow.HasTurn
                        && BattlefieldQueries.TryGetReferenceSide(ctx.Entities, ctx.Battle, conditionOwner, out var side)
                        && (side == tiedEvent.Payload.Flow.TurnSide) == (condition.Type == ConditionType.ActiveTurnIsAlly);
                case ConditionType.InterruptedEventTypeEquals:
                    return tiedEvent.Type == BattleEventType.InterruptionOccurred
                        && (uint)tiedEvent.Payload.Interruption.InterruptedType == condition.ReferenceID;
                case ConditionType.OwnerIsActionTarget:
                    return IsActionTarget(conditionOwner, tiedEvent, ref ctx);
                case ConditionType.SourceIsEnemy:
                    return BattlefieldQueries.TryGetReferenceSide(ctx.Entities, ctx.Battle, conditionOwner, out var receiverSide)
                        && BattlefieldQueries.TryGetReferenceSide(ctx.Entities, ctx.Battle, tiedEvent.Source, out var enemySide)
                        && receiverSide != enemySide;
                case ConditionType.SourceIsOtherAlly:
                    return conditionOwner != tiedEvent.Source
                        && BattlefieldQueries.TryGetReferenceSide(ctx.Entities, ctx.Battle, conditionOwner, out var ownerSide)
                        && BattlefieldQueries.TryGetReferenceSide(ctx.Entities, ctx.Battle, tiedEvent.Source, out var sourceSide)
                        && ownerSide == sourceSide;
                case ConditionType.FromInterruptionResponse:
                case ConditionType.FromInterceptionTrigger:
                    var origin = tiedEvent.Type == BattleEventType.InterruptionOccurred
                        ? tiedEvent.Payload.Interruption.Origin : tiedEvent.ActionData.Interception;
                    return origin.IsSet && origin.BehaviourID == behaviourID
                        && origin.RegistrationIndex == registrationIndex
                        && (condition.Type == ConditionType.FromInterceptionTrigger
                            ? origin.TriggerIndex : origin.ResponseTriggerIndex) == condition.ReferenceID
                        && ownerID == origin.OwnerRuntimeID;
                case ConditionType.CanAttemptAutomaticAction:
                    var action = new PlannedAction
                    {
                        Source = conditionOwner, PrimaryTarget = tiedEvent.Target,
                        CharacterAction = (CharacterActionType)condition.ReferenceID,
                    };
                    return condition.ReferenceID <= byte.MaxValue
                        && ActionQueueService.TryActive(ctx.Entities, ctx.Battle, out _, out var active)
                        && ActionQueueService.SelectAutomaticDefinition(ctx.Entities, ref action)
                        && ActionQueueService.PrepareAttempt(ctx.Entities, ctx.Battle, active, ref action, false, out _);
            }
            Entity resolvedEntity = ResolveTargetEntity(conditionOwner, condition, tiedEvent);
            if (resolvedEntity == Entity.Null)
            {
                return false;
            }

            return ConditionFulfilled(resolvedEntity, condition, tiedEvent, ref ctx);
        }

        private static bool IsActionTarget(Entity owner, BattleEvent evt, ref BattleContext ctx)
        {
            if (evt.Type != BattleEventType.ActionAttemptStarted) return false;
            var em = ctx.Entities;
            int index = ActionResolution.Find(ctx.ActionExecutionStates, evt.ActionData.ActionExecutionID);
            if (index < 0 || !ActionQueueService.TryActive(em, ctx.Battle, out _, out var active))
                return false;
            var action = ctx.ActionExecutionStates[index].Action;
            if (!ActionQueueService.PrepareAttempt(em, ctx.Battle, active, ref action,
                action.Origin == ActionOrigin.PlayerPlanned, out _))
                return false;
            if (action.TargetMode != ActionTargetMode.AllEnemies)
                return owner == action.PrimaryTarget;
            FixedList512Bytes<Entity> targets = default;
            if (!BattlefieldQueries.TryCollectLivingCombatants(em, ctx.Battle, action.Source, false, ref targets))
                return false;
            foreach (var target in targets)
                if (target == owner) return true;
            return false;
        }

        private static bool ConditionFulfilled(
            Entity targetEntity,
            EventConditionBlob condition,
            BattleEvent tiedEvent,
            ref BattleContext ctx
        )
        {
            switch (condition.Type)
            {
                case ConditionType.RuntimeIDEquals:
                    return ctx.CardRuntimeIDLookup.HasComponent(targetEntity)
                        && ctx.CardRuntimeIDLookup[targetEntity].Value == condition.ReferenceID;
                case ConditionType.EnergyAtLeast:
                    return ctx.Entities.HasComponent<HeldSuperchargedEnergy>(targetEntity)
                        && ctx.Entities.GetComponentData<HeldSuperchargedEnergy>(targetEntity).Value >= condition.Value;
                case ConditionType.ActionTypeEquals:
                    var action = tiedEvent.Type switch
                    {
                        BattleEventType.InterruptionOccurred => tiedEvent.Payload.Interruption.OriginalAction,
                        BattleEventType.DeathRequested or BattleEventType.DeathResolved or BattleEventType.EntityKilled
                            => tiedEvent.Payload.Lifecycle.CausingAction,
                        _ => tiedEvent.ActionData,
                    };
                    return (uint)action.ActionType == condition.ReferenceID;
                case ConditionType.HPBelowPercent:
                {
                    if (!ctx.HealthLookup.HasComponent(targetEntity))
                        return false;

                    CurrentHealth hp = ctx.HealthLookup[targetEntity];
                    CharacterRuntimeStatBaseline stats = ctx.StatsLookup[targetEntity];

                    float percent = hp.Value / stats.MaxHealth * 100f;
                    return percent < condition.Value;
                }

                case ConditionType.HPAbovePercent:
                {
                    if (!ctx.HealthLookup.HasComponent(targetEntity))
                        return false;

                    CurrentHealth hp = ctx.HealthLookup[targetEntity];
                    CharacterRuntimeStatBaseline stats = ctx.StatsLookup[targetEntity];

                    float percent = hp.Value / stats.MaxHealth * 100f;
                    return percent > condition.Value;
                }

                case ConditionType.HPBelowFlat:
                {
                    if (!ctx.HealthLookup.HasComponent(targetEntity))
                        return false;

                    return ctx.HealthLookup[targetEntity].Value < condition.Value;
                }

                case ConditionType.HPAboveFlat:
                {
                    if (!ctx.HealthLookup.HasComponent(targetEntity))
                        return false;

                    return ctx.HealthLookup[targetEntity].Value > condition.Value;
                }

                case ConditionType.DamageAbove:
                {
                    return tiedEvent.Payload.Damage.FinalDamage > condition.Value;
                }

                case ConditionType.DamageBelow:
                {
                    return tiedEvent.Payload.Damage.FinalDamage < condition.Value;
                }

                default:
                    return false;
            }
        }

        private static Entity ResolveTargetEntity(
            Entity conditionOwner,
            EventConditionBlob condition,
            BattleEvent tiedEvent
        )
        {
            Entity entity;

            switch (condition.Target)
            {
                case ConditionTarget.InterruptedSource:
                    return tiedEvent.Payload.Interruption.OriginalSource;
                case ConditionTarget.InterruptedActionSource:
                    return tiedEvent.Payload.Interruption.OriginalActionSource;
                case ConditionTarget.InterruptedActionTarget:
                    return tiedEvent.Payload.Interruption.OriginalActionTarget;
                case ConditionTarget.Self:
                    entity = conditionOwner;
                    break;

                case ConditionTarget.Target:
                    if (tiedEvent.Scope == BattleEventScope.Global && tiedEvent.Type != BattleEventType.InterruptionOccurred
                        && tiedEvent.Type != BattleEventType.ActionAttemptStarted
                        && tiedEvent.Type != BattleEventType.ActionCompleted
                        && tiedEvent.Type != BattleEventType.DeathRequested && tiedEvent.Type != BattleEventType.DeathResolved
                        && tiedEvent.Type != BattleEventType.EntityKilled && tiedEvent.Type != BattleEventType.EntityRevived)
                    {
                        Logging.Warn(
                            LogCategory.VM,
                            $"Target requested on GLOBAL event {tiedEvent.Type}"
                        );
                        entity = Entity.Null;
                    }
                    else
                    {
                        entity = tiedEvent.Target;
                    }
                    break;

                case ConditionTarget.Source:
                    entity = tiedEvent.Source;
                    break;

                default:
                    entity = conditionOwner;
                    break;
            }

            return entity;
        }
    }
}
