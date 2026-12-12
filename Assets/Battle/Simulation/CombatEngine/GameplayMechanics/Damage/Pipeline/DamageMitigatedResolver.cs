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
using Unity.Entities;

namespace Archeus.Battle.Events.Resolvers
{
    public static class DamageMitigatedResolver
    {
        public static void Resolve(
            ref BattleContext ctx,
            BattleEvent evt,
            in EventEmissionContext emissionContext
        )
        {
            Entity target = evt.Target;

            float mitigatedDamageToTarget = evt.Payload.Damage.FinalDamage;

            if (!evt.Payload.Damage.IsFlat)
            {
                float finalDefense = StatResolver.Resolve(target, StatType.Defense, ref ctx);
                mitigatedDamageToTarget = Math.Max(1f, mitigatedDamageToTarget - finalDefense);
            }

            // add stability interactions, a more complex defense and damage calculation formula, and a higher damage floor depending on gameplay

            BattleEvent damageFinalisedEvent = new BattleEvent
            {
                Type = BattleEventType.DamageFinalised,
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
                        FinalDamage = mitigatedDamageToTarget,
                        DidCrit = evt.Payload.Damage.DidCrit,
                        CritMultiplier = evt.Payload.Damage.CritMultiplier,
                    },
                },
                StructuralData = evt.StructuralData,
            };

            BattleEventEmitter.EmitContinuationEvent(
                damageFinalisedEvent,
                ref ctx.ChainedEventQueue,
                in emissionContext
            );
        }
    }
}
