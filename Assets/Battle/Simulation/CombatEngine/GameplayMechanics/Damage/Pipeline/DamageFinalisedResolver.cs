using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Stats;
using Archeus.Core.Debugging;
using Unity.Entities;

namespace Archeus.Battle.Events.Resolvers
{
    public static class DamageFinalisedResolver
    {
        public static void Resolve(
            ref BattleContext ctx,
            BattleEvent evt,
            in EventEmissionContext emissionContext
        )
        {
            Entity target = evt.Target;

            // hook in final damage modifications within this event, and lead character damage reduction is guaranteed to take the highest priority of damage modification in the damage pipeline
            float finalDamageDealt = evt.Payload.Damage.IsFlat ? evt.Payload.Damage.FinalDamage : Math.Max(
                1f, // eventually, replace this with a battle context initialised damage floor
                evt.Payload.Damage.FinalDamage * (1 - ResolveLeadDamageReduction(target, ref ctx))
            );

            BattleEvent damageResolvedEvent = new BattleEvent
            {
                Type = BattleEventType.DamageResolved,
                Scope = evt.Scope,
                Source = evt.Source,
                Target = target,
                Payload = new EventPayload
                {
                    Damage = new DamagePayload
                    {
                        AttackMultiplier = evt.Payload.Damage.AttackMultiplier,
                        IsFlat = evt.Payload.Damage.IsFlat,
                        BaseDamage = evt.Payload.Damage.BaseDamage,
                        FinalDamage = finalDamageDealt,
                        DidCrit = evt.Payload.Damage.DidCrit,
                        CritMultiplier = evt.Payload.Damage.CritMultiplier,
                    },
                },
                StructuralData = evt.StructuralData,
            };

            BattleEventEmitter.EmitContinuationEvent(
                damageResolvedEvent,
                ref ctx.ChainedEventQueue,
                in emissionContext
            );
        }

        private static float ResolveLeadDamageReduction(Entity target, ref BattleContext ctx)
        {
            EntityManager em = ctx.Entities;

            if (!em.HasComponent<CardOwner>(target))
                return 0f;

            Entity owner = em.GetComponentData<CardOwner>(target).Player;

            if (!ActionQueueService.Belongs(em, owner, ctx.Battle))
                return 0f;

            if (!em.HasComponent<LeadCharacter>(owner))
                return 0f;

            Entity lead = em.GetComponentData<LeadCharacter>(owner).Value;

            if (target != lead)
                return 0f;

            if (!em.HasBuffer<BattleParticipant>(owner))
                return 0f;

            int attackingForceCount = 0;

            foreach (BattleParticipant field in em.GetBuffer<BattleParticipant>(owner))
            {
                bool isAttackingForce =
                    field.Position == FieldPosition.AttackingForceSlot1
                    || field.Position == FieldPosition.AttackingForceSlot2
                    || field.Position == FieldPosition.AttackingForceSlot3;

                if (!isAttackingForce)
                    continue;

                if (field.Card == target)
                    continue;

                if (!ActionQueueService.IsLivingFieldActor(em, field.Card, ctx.Battle))
                    continue;

                if (!em.HasComponent<CharacterTag>(field.Card))
                    continue;

                attackingForceCount++;
            }

            Logging.Info(
                LogCategory.Testing,
                $"[LEAD PROTECTION] Target={target.Index} | "
                    + $"Owner={owner.Index} | "
                    + $"AttackingForceCount={attackingForceCount}"
            );

            return attackingForceCount switch
            {
                0 => 0f,
                1 => 0.4f,
                2 => 0.6f,
                3 => 0.8f,
                _ => 0f,
            };
        }
    }
}
