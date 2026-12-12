using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Runtime;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Stats;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Events.Resolvers
{
    public static class CharacterLifecycle
    {
        public static bool IsDead(EntityManager entities, Entity character) =>
            entities.HasComponent<Dead>(character) && entities.IsComponentEnabled<Dead>(character);

        public static void RecordLethalHit(ref BattleContext context, in BattleEvent hit)
        {
            var candidate = new BattleEvent
            {
                Type = BattleEventType.DeathRequested,
                Scope = BattleEventScope.Global,
                Source = hit.Source,
                Target = hit.Target,
                StructuralData = hit.StructuralData,
                ExecutionData = hit.ExecutionData,
                Payload = new EventPayload
                {
                    Damage = hit.Payload.Damage,
                    Lifecycle = new LifecyclePayload
                    {
                        CharacterID = ActionOrderPublication.RuntimeID(context.Entities, hit.Target),
                        ResponsibleCharacterID = ActionOrderPublication.RuntimeID(context.Entities, hit.Source),
                        CausingAction = hit.ActionData,
                        CausingOperationID = hit.ExecutionData.OperationID,
                        BehaviourInstanceID = hit.BehaviourInstanceID,
                        OriginInstanceID = hit.OriginInstanceID,
                    },
                },
            };
            // A heal followed by another lethal crossing replaces the previous attribution.
            for (int i = 0; i < context.DeathCandidates.Length; i++)
            {
                if (context.DeathCandidates[i].Target != hit.Target)
                    continue;
                context.DeathCandidates[i] = candidate;
                return;
            }
            context.DeathCandidates.Add(candidate);
        }

        private static bool HasHealth(ref BattleContext context, Entity target) =>
            BattlefieldQueries.Belongs(context.Entities, target, context.Battle)
            && context.HealthLookup.HasComponent(target) && context.StatsLookup.HasComponent(target);

        private static bool CanDie(ref BattleContext context, Entity target) =>
            HasHealth(ref context, target) && context.Entities.HasComponent<Dead>(target)
            && !IsDead(context.Entities, target) && context.HealthLookup[target].Value <= 0;

        public static void Resolve(BattleEvent evt, ref BattleContext context, in EventEmissionContext emission)
        {
            switch (evt.Type)
            {
                case BattleEventType.DeathRequested:
                    if (CanDie(ref context, evt.Target))
                        ContinueAs(BattleEventType.DeathResolved, evt, ref context, in emission);
                    break;
                case BattleEventType.DeathResolved:
                    if (CanDie(ref context, evt.Target))
                        CommitDeath(evt, ref context);
                    break;
                case BattleEventType.RevivalRequested:
                    if (HasHealth(ref context, evt.Target) && IsDead(context.Entities, evt.Target))
                        ContinueAs(BattleEventType.RevivalResolved, evt, ref context, in emission);
                    break;
                case BattleEventType.RevivalResolved:
                    if (HasHealth(ref context, evt.Target) && IsDead(context.Entities, evt.Target))
                        Revive(evt, ref context, in emission);
                    break;
                case BattleEventType.HealingRequested:
                    Heal(evt, ref context);
                    break;
            }
        }

        private static void ContinueAs(BattleEventType type, BattleEvent evt, ref BattleContext context,
            in EventEmissionContext emission)
        {
            evt.Type = type;
            BattleEventEmitter.EmitContinuationEvent(evt, ref context.ChainedEventQueue, in emission);
        }

        private static void CommitDeath(BattleEvent evt, ref BattleContext context)
        {
            var entities = context.Entities;
            var counter = entities.GetComponentData<BattleDeathCounter>(context.Battle);
            if (counter.LastOrdinal == uint.MaxValue)
            {
                ActionQueueService.Fail(entities, context.Battle, SchedulerFailure.IdentityExhausted);
                return;
            }

            var payload = evt.Payload.Lifecycle;
            payload.DeathOrdinal = ++counter.LastOrdinal;
            entities.SetComponentData(context.Battle, counter);
            var state = new Dead { LastDeath = payload };
            if (TryGetPlayer(entities, evt.Target, context.Battle, out Entity player))
            {
                var field = entities.GetBuffer<BattleParticipant>(player);
                for (int i = field.Length - 1; i >= 0; i--)
                {
                    var participant = field[i];
                    if (participant.Card != evt.Target)
                        continue;
                    if (!state.HadFieldPosition || participant.Position < state.PreviousPosition)
                        state.PreviousPosition = participant.Position;
                    state.HadFieldPosition = true;
                    field.RemoveAt(i);
                }
                if (entities.HasComponent<LeadCharacter>(player)
                    && entities.GetComponentData<LeadCharacter>(player).Value == evt.Target)
                    entities.SetComponentData(player, new LeadCharacter { Value = Entity.Null });
                RemoveFromReserve(entities, player, evt.Target);
            }
            entities.SetComponentData(evt.Target, state);
            entities.SetComponentEnabled<Dead>(evt.Target, true);

            context.DeceasedOwners.Add(evt.Target);
            EmitFact(evt, payload, Presentation.Facts.PresentationFactType.EntityKilled, ref context);
            evt.Type = BattleEventType.EntityKilled;
            evt.Payload.Lifecycle = payload;
            evt.ExecutionData = default;
            evt.ActionData = default;
            evt.Validity = default;
            evt.StructuralData.ParentFrameID = EventStructuralData.InvalidParentFrameID;
            evt.StructuralData.ValidityParentFrameID = EventStructuralData.InvalidParentFrameID;
            context.DeathNotifications.Add(evt);
        }

        private static void Revive(BattleEvent evt, ref BattleContext context, in EventEmissionContext emission)
        {
            var entities = context.Entities;
            if (!TryGetPlayer(entities, evt.Target, context.Battle, out Entity player))
                return;
            var death = entities.GetComponentData<Dead>(evt.Target);
            var field = entities.GetBuffer<BattleParticipant>(player);
            if (!TryFindRevivalPosition(field, in death, out FieldPosition position))
                return;
            float maximum = StatResolver.Resolve(evt.Target, StatType.MaxHealth, ref context);
            float requested = evt.Payload.Lifecycle.Health;
            float health = evt.Payload.Lifecycle.HealthIsFraction ? requested * maximum : requested;
            if (!float.IsFinite(health) || !float.IsFinite(maximum) || health <= 0f || maximum <= 0f)
                return;

            health = Math.Min(health, maximum);
            field.Add(new BattleParticipant { Card = evt.Target, Position = position });
            if (position == FieldPosition.Lead
                && entities.HasComponent<LeadCharacter>(player)
                && entities.GetComponentData<LeadCharacter>(player).Value == Entity.Null)
                entities.SetComponentData(player, new LeadCharacter { Value = evt.Target });
            context.HealthLookup[evt.Target] = new CurrentHealth { Value = health };
            entities.SetComponentEnabled<Dead>(evt.Target, false);
            context.CommittedOperations.Add(evt.ExecutionData.OperationID);
            var payload = death.LastDeath;
            payload.Health = health;
            evt.Payload.Lifecycle = payload;
            EmitFact(evt, payload, Presentation.Facts.PresentationFactType.EntityRevived, ref context);
            ContinueAs(BattleEventType.EntityRevived, evt, ref context, in emission);
        }

        private static void Heal(BattleEvent evt, ref BattleContext context)
        {
            if (!HasHealth(ref context, evt.Target) || IsDead(context.Entities, evt.Target))
                return;
            float maximum = StatResolver.Resolve(evt.Target, StatType.MaxHealth, ref context);
            float requested = evt.Payload.Lifecycle.Health;
            float amount = evt.Payload.Lifecycle.HealthIsFraction ? requested * maximum : requested;
            if (!float.IsFinite(amount) || amount <= 0f || !float.IsFinite(maximum) || maximum <= 0f)
                return;
            var health = context.HealthLookup[evt.Target];
            health.Value = Math.Max(health.Value, Math.Min(maximum, health.Value + amount));
            context.HealthLookup[evt.Target] = health;
            context.CommittedOperations.Add(evt.ExecutionData.OperationID);
        }

        private static bool TryGetPlayer(EntityManager entities, Entity character, Entity battle, out Entity player)
        {
            player = entities.HasComponent<CardOwner>(character)
                ? entities.GetComponentData<CardOwner>(character).Player : Entity.Null;
            return BattlefieldQueries.Belongs(entities, player, battle)
                && entities.HasBuffer<BattleParticipant>(player);
        }

        private static void RemoveFromReserve(EntityManager entities, Entity player, Entity character)
        {
            if (entities.HasBuffer<HandCard>(player))
            {
                var hand = entities.GetBuffer<HandCard>(player);
                for (int i = hand.Length - 1; i >= 0; i--)
                    if (hand[i].Card == character) hand.RemoveAt(i);
            }
            if (entities.HasBuffer<DeckCard>(player))
            {
                var deck = entities.GetBuffer<DeckCard>(player);
                for (int i = deck.Length - 1; i >= 0; i--)
                    if (deck[i].Card == character) deck.RemoveAt(i);
            }
        }

        private static bool TryFindRevivalPosition(DynamicBuffer<BattleParticipant> field, in Dead death,
            out FieldPosition position)
        {
            if (death.HadFieldPosition)
            {
                position = death.PreviousPosition;
                return CardZoneResolver.IsFieldPositionFree(position, field);
            }
            for (var slot = FieldPosition.AttackingForceSlot1; slot <= FieldPosition.AttackingForceSlot3; slot++)
            {
                if (!CardZoneResolver.IsFieldPositionFree(slot, field))
                    continue;
                position = slot;
                return true;
            }
            position = default;
            return false;
        }

        private static void EmitFact(BattleEvent evt, LifecyclePayload payload,
            Presentation.Facts.PresentationFactType type, ref BattleContext context)
        {
            var metadata = new Presentation.Facts.PresentationFactMetadata
            {
                BattleRuntimeID = context.BattleID,
                Sequence = context.PresentationSequenceCounter.ValueRW.NextSequence++,
                SourceRuntimeID = ActionOrderPublication.RuntimeID(context.Entities, evt.Source),
                TargetRuntimeID = payload.CharacterID,
                HitIndex = Presentation.Facts.PresentationFactMetadata.NoHit,
                ActionResultIndex = Presentation.Facts.PresentationFactMetadata.NoActionResult,
                GroupID = evt.StructuralData.GroupID,
                Generation = evt.StructuralData.Generation,
            };
            context.PresentationFactQueue.Add(new Buffers.Presentation.PresentationFact
            {
                FactType = type,
                FactMetadata = metadata,
                FactPayload = new Presentation.Facts.PresentationFactPayload
                {
                    Lifecycle = new Presentation.Facts.PresentationLifecyclePayload
                    {
                        DeathOrdinal = payload.DeathOrdinal,
                        Health = payload.Health,
                    },
                },
            });
        }
    }
}
