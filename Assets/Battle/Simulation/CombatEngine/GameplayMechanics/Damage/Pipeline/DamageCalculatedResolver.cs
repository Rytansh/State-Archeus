using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Stats;
using Unity.Entities;

namespace Archeus.Battle.Events.Resolvers
{
    public static class DamageCalculatedResolver
    {
        public static void Resolve(
            ref BattleContext ctx,
            BattleEvent evt,
            in EventEmissionContext emissionContext
        )
        {
            Entity attacker = evt.Source;

            float amplifiedDamage = evt.Payload.Damage.FinalDamage;

            float criticalRate = StatResolver.Resolve(attacker, StatType.CritRate, ref ctx);
            float critMultiplier = 1f;

            //apply multipliers, modifiers, etc all to amplifiedDamage.
            amplifiedDamage *= evt.Payload.Damage.AttackMultiplier;

            BattleRNG battleRNG = ctx.RNGLookup[ctx.Battle];
            bool didCrit = BattleRNGService.RollChance(ref battleRNG, criticalRate);
            ctx.RNGLookup[ctx.Battle] = battleRNG;

            if (didCrit)
            {
                float criticalDamage = StatResolver.Resolve(attacker, StatType.CritDamage, ref ctx);
                critMultiplier = 1 + criticalDamage / 100;
                amplifiedDamage *= critMultiplier;
            }

            BattleEvent damageMitigatedEvent = new BattleEvent
            {
                Type = BattleEventType.DamageMitigated,
                Scope = evt.Scope,
                Source = attacker,
                Target = evt.Target,
                Payload = new EventPayload
                {
                    Damage = new DamagePayload
                    {
                        AttackMultiplier = evt.Payload.Damage.AttackMultiplier,
                        BaseDamage = evt.Payload.Damage.BaseDamage,
                        FinalDamage = amplifiedDamage,
                        DidCrit = didCrit,
                        CritMultiplier = critMultiplier,
                    },
                },
                StructuralData = evt.StructuralData,
            };

            BattleEventEmitter.EmitContinuationEvent(
                damageMitigatedEvent,
                ref ctx.ChainedEventQueue,
                in emissionContext
            );
        }
    }
}
