using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;

namespace Archeus.Battle.Events.Resolvers
{
    public static class BattleEventResolver
    {
        public static void Resolve(
            BattleEvent evt,
            ref BattleContext context,
            in EventEmissionContext emissionContext
        )
        {
            switch (evt.Type)
            {
                case BattleEventType.ActionAttemptStarted:
                    Archeus.Battle.Scheduling.ActionResolution.Authorize(
                        evt,
                        ref context,
                        in emissionContext
                    );
                    break;
                case BattleEventType.ActionPerformed:
                    Archeus.Battle.Scheduling.ActionResolution.Perform(
                        evt,
                        ref context,
                        in emissionContext
                    );
                    break;
                case BattleEventType.DamageRequested:
                    DamageRequestResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.DamageConfirmed:
                    DamageConfirmedResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.DamageCalculated:
                    DamageCalculatedResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.DamageMitigated:
                    DamageMitigatedResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.DamageFinalised:
                    DamageFinalisedResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.DamageResolved:
                    DamageResolvedResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.EffectApplicationRequested:
                    EffectApplicationRequestedResolver.Resolve(
                        ref context,
                        evt,
                        in emissionContext
                    );
                    break;
                case BattleEventType.EffectApplicationResolved:
                    EffectApplicationResolvedResolver.Resolve(ref context, evt, in emissionContext);
                    break;
                case BattleEventType.DeathRequested:
                case BattleEventType.DeathResolved:
                case BattleEventType.RevivalRequested:
                case BattleEventType.RevivalResolved:
                    CharacterLifecycle.Resolve(evt, ref context, in emissionContext);
                    break;
                case BattleEventType.HealingRequested:
                    HealingResolver.Resolve(evt, ref context, in emissionContext);
                    break;
                default:
                    return;
            }
        }
    }
}
