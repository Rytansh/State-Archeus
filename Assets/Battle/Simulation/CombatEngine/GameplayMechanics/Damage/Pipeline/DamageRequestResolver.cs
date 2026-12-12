using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Runtime;
using Unity.Entities;

namespace Archeus.Battle.Events.Resolvers
{
    public static class DamageRequestResolver
    {
        public static void Resolve(
            ref BattleContext ctx,
            BattleEvent evt,
            in EventEmissionContext emissionContext
        )
        {
            Entity attacker = evt.Source;
            Entity target = evt.Target;

            if (!BattlefieldQueries.Belongs(ctx.Entities, target, ctx.Battle)
                || !ctx.StatsLookup.HasComponent(target) || !ctx.HealthLookup.HasComponent(target)
                || CharacterLifecycle.IsDead(ctx.Entities, target))
                return;
            if (!evt.Payload.Damage.IsFlat && (!ctx.StatsLookup.HasComponent(attacker)
                || !ctx.HealthLookup.HasComponent(attacker)))
                return;

            // add evasion mechanics and other mechanics that could fail the hit here

            BattleEvent damageConfirmedEvent = new BattleEvent
            {
                Type = BattleEventType.DamageConfirmed,
                Scope = evt.Scope,
                Source = attacker,
                Target = target,
                Payload = new EventPayload
                {
                    Damage = evt.Payload.Damage,
                },
                StructuralData = evt.StructuralData,
            };

            BattleEventEmitter.EmitContinuationEvent(
                damageConfirmedEvent,
                ref ctx.ChainedEventQueue,
                in emissionContext
            );
        }
    }
}
