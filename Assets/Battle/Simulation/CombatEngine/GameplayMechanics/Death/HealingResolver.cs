using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Stats;

namespace Archeus.Battle.Events.Resolvers
{
    internal static class HealingResolver
    {
        public static void Resolve(BattleEvent evt, ref BattleContext context, in EventEmissionContext emission)
        {
            var target = evt.Target;
            if (!BattlefieldQueries.Belongs(context.Entities, target, context.Battle)
                || !context.HealthLookup.HasComponent(target) || !context.StatsLookup.HasComponent(target)
                || CharacterLifecycle.IsDead(context.Entities, target))
                return;

            float maximum = StatResolver.Resolve(target, StatType.MaxHealth, ref context);
            float requested = evt.Payload.Lifecycle.Health;
            if (evt.Payload.Lifecycle.HealthIsFraction)
                requested *= maximum;
            if (!float.IsFinite(requested) || requested <= 0 || !float.IsFinite(maximum) || maximum <= 0)
                return;

            var health = context.HealthLookup[target];
            float before = health.Value;
            health.Value = Math.Max(before, Math.Min(maximum, before + requested));
            context.HealthLookup[target] = health;
            evt.Type = BattleEventType.HealingApplied;
            evt.Payload.Healing = new HealingPayload
            {
                Requested = requested, HealthBefore = before, HealthAfter = health.Value, MaxHealth = maximum,
            };
            uint targetID = ActionOrderPublication.RuntimeID(context.Entities, target);
            context.OperationResults.Record(evt.ExecutionData.OperationID, targetID, evt.Payload.Healing.Restored);
            ActionTargetTotals.AddHealing(context.ActionTotals, evt.ActionData.ActionExecutionID, targetID,
                requested, evt.Payload.Healing.Restored);
            ActionResolution.MarkApplied(ref context, evt.ActionData.ActionExecutionID);
            context.PresentationFactQueue.Add(new PresentationFact
            {
                FactType = PresentationFactType.HealingApplied,
                FactMetadata = new PresentationFactMetadata
                {
                    BattleRuntimeID = context.BattleID,
                    Sequence = context.PresentationSequenceCounter.ValueRW.NextSequence++,
                    SourceRuntimeID = ActionOrderPublication.RuntimeID(context.Entities, evt.Source),
                    TargetRuntimeID = targetID,
                    ActionExecutionID = evt.ActionData.ActionExecutionID,
                    ActionDefinitionID = evt.ActionData.ActionDefinitionID,
                    HitIndex = PresentationFactMetadata.NoHit,
                    ActionResultIndex = evt.ActionData.ActionResultGroupIndex,
                    GroupID = evt.StructuralData.GroupID,
                    Generation = evt.StructuralData.Generation,
                },
                FactPayload = new PresentationFactPayload { Healing = evt.Payload.Healing },
            });
            BattleEventEmitter.EmitContinuationEvent(evt, ref context.ChainedEventQueue, in emission);
        }
    }
}
