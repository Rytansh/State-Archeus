using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Stats;
using Unity.Entities;

namespace Archeus.Battle.Events.Resolvers
{
    public static class DamageConfirmedResolver
    {
        public static void Resolve(
            ref BattleContext ctx,
            BattleEvent evt,
            in EventEmissionContext emissionContext
        )
        {
            Entity attacker = evt.Source;

            //only resolve the base damage after the damage is confirmed - use the character's Attack as the baseline damage source (will be amplified in the damagecalculator)
            float baseDamage = evt.Payload.Damage.IsFlat
                ? evt.Payload.Damage.BaseDamage : StatResolver.Resolve(attacker, StatType.Attack, ref ctx);

            BattleEvent damageCalaculatedEvent = new BattleEvent
            {
                Type = BattleEventType.DamageCalculated,
                Scope = evt.Scope,
                Source = attacker,
                Target = evt.Target,
                Payload = new EventPayload
                {
                    Damage = new DamagePayload
                    {
                        AttackMultiplier = evt.Payload.Damage.AttackMultiplier,
                        IsFlat = evt.Payload.Damage.IsFlat,
                        BaseDamage = baseDamage,
                        FinalDamage = baseDamage,
                    },
                },
                StructuralData = evt.StructuralData,
            };

            BattleEventEmitter.EmitContinuationEvent(
                damageCalaculatedEvent,
                ref ctx.ChainedEventQueue,
                in emissionContext
            );
        }
    }
}
