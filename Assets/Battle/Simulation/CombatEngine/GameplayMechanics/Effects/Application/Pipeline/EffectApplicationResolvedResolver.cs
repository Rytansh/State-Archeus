using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Core.Debugging;
using Unity.Entities;
using Archeus.Battle.Runtime;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Scheduling;
using Archeus.Battle.VM.Execution;

namespace Archeus.Battle.Events.Resolvers
{
    public static class EffectApplicationResolvedResolver
    {
        public static void Resolve(
            ref BattleContext ctx,
            BattleEvent evt,
            in EventEmissionContext emissionContext
        )
        {
            //validate effect application and apply mutations

            Entity target = evt.Target;

            if (!BattlefieldQueries.Belongs(ctx.Entities, target, ctx.Battle)
                || CharacterLifecycle.IsDead(ctx.Entities, target) || !ctx.EffectLookup.HasBuffer(target))
                return;

            DynamicBuffer<ActiveEffect> activeEffects = ctx.EffectLookup[target];
            ref var registry = ref ctx.BattleRegistryReference.Value;
            int definition = evt.Payload.Effect.EffectIndex;
            if ((uint)definition >= (uint)registry.Effects.Length)
                return;
            ref var effectDef = ref registry.Effects[definition];
            var provider = ApplyEffect(activeEffects, evt, ref effectDef, ref ctx);
            if (!provider.IsSet)
                return;
            ctx.OperationResults.Record(evt.ExecutionData.OperationID,
                ActionOrderPublication.RuntimeID(ctx.Entities, target));
            Archeus.Battle.Scheduling.ActionResolution.MarkApplied(
                ref ctx,
                evt.ActionData.ActionExecutionID
            );

            if (evt.Payload.Effect.Duration != -1)
            {
                Logging.Info(
                    LogCategory.Testing,
                    $"Applied effect {evt.Payload.Effect.EffectIndex} to target {target.Index} with strength {evt.Payload.Effect.Strength}% for {evt.Payload.Effect.Duration} turns. This effect has {effectDef.StatModifiers.Length} stat modifiers."
                );
            }
            else
            {
                Logging.Info(
                    LogCategory.Testing,
                    $"Applied effect {evt.Payload.Effect.EffectIndex} to target {target.Index} with strength {evt.Payload.Effect.Strength}% permanently. This effect has {effectDef.StatModifiers.Length} stat modifiers."
                );
            }

            BattleEvent effectAppliedEvent = new BattleEvent
            {
                Type = BattleEventType.EffectApplied,
                Scope = BattleEventScope.Targeted,
                Source = evt.Source,
                Target = evt.Target,
                Payload = new EventPayload
                {
                    Effect = new EffectPayload
                    {
                        EffectIndex = evt.Payload.Effect.EffectIndex,
                        InstanceID = provider.ID,
                        Strength = evt.Payload.Effect.Strength,
                        Duration = evt.Payload.Effect.Duration,
                        IsPermanent = evt.Payload.Effect.IsPermanent,
                    },
                },
                StructuralData = evt.StructuralData,
                Provider = provider,
            };

            BattleEventEmitter.EmitContinuationEvent(effectAppliedEvent, ref ctx.ChainedEventQueue, in emissionContext);
        }

        private static GameplayProvider ApplyEffect(DynamicBuffer<ActiveEffect> effects, BattleEvent evt,
            ref Archeus.Content.Blobs.EffectBlob definition, ref BattleContext context)
        {
            int effectIndex = evt.Payload.Effect.EffectIndex;
            if (definition.StackBehaviour is not (StackingBehaviour.AddInstance or StackingBehaviour.RefreshDuration
                or StackingBehaviour.IgnoreIfInstanceExists))
                return default;

            int existingIndex = definition.StackBehaviour == StackingBehaviour.AddInstance
                ? -1 : FindExistingEffect(effects, effectIndex);
            if (existingIndex >= 0 && definition.StackBehaviour != StackingBehaviour.RefreshDuration)
                return default;

            var effect = existingIndex >= 0 ? effects[existingIndex] : new ActiveEffect
            {
                EffectIndex = effectIndex,
                Stacks = 1,
                Strength = evt.Payload.Effect.Strength,
                IsPermanent = evt.Payload.Effect.IsPermanent,
                Source = evt.Source,
            };
            effect.RemainingDuration = evt.Payload.Effect.Duration;
            var memory = new GameplayMemoryStore(context.Entities, context.Battle);
            bool created = !effect.Provider.IsSet;
            if (created)
            {
                ulong id = memory.CreateBaked(GameplayMemoryScopeKind.Effect,
                    ActionOrderPublication.RuntimeID(context.Entities, evt.Target), 0, effectIndex);
                memory.TryGetProvider(id, GameplayMemoryScopeKind.Effect, out effect.Provider);
            }
            if (existingIndex >= 0)
                effects[existingIndex] = effect;
            else
                effects.Add(effect);
            if (created)
                for (int i = 0; i < definition.BehaviourIndices.Length; i++)
                {
                    int behaviour = definition.BehaviourIndices[i];
                    if (behaviour < 0)
                        continue;
                    int order = BehaviourRegistration.RegisterProvided(context.Entities, context.Battle,
                        evt.Target, behaviour, effect.Provider);
                    memory.Bind(evt.Target, GameplayMemoryOperands.Binding("Effect"), effect.Provider.ID, order,
                        expectedKind: GameplayMemoryScopeKind.Effect);
                }
            return effect.Provider;
        }

        private static int FindExistingEffect(DynamicBuffer<ActiveEffect> effects, int effectIndex)
        {
            for (int i = 0; i < effects.Length; i++)
            {
                if (effects[i].EffectIndex == effectIndex)
                    return i;
            }

            return -1;
        }
    }
}
