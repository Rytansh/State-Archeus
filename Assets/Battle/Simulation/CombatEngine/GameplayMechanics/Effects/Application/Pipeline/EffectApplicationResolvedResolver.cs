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
            ulong instanceID = ApplyEffect(activeEffects, evt, ref effectDef, ref ctx);
            if (instanceID == 0)
                return;
            ctx.CommittedOperations.Add(evt.ExecutionData.OperationID);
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
                        InstanceID = instanceID,
                        Strength = evt.Payload.Effect.Strength,
                        Duration = evt.Payload.Effect.Duration,
                        IsPermanent = evt.Payload.Effect.IsPermanent,
                    },
                },
                StructuralData = evt.StructuralData,
            };

            var effectEmission = emissionContext;
            effectEmission.OriginInstanceID = instanceID;
            BattleEventEmitter.EmitContinuationEvent(effectAppliedEvent, ref ctx.ChainedEventQueue, in effectEmission);
        }

        private static ulong ApplyEffect(DynamicBuffer<ActiveEffect> effects, BattleEvent evt,
            ref Archeus.Content.Blobs.EffectBlob definition, ref BattleContext context)
        {
            int effectIndex = evt.Payload.Effect.EffectIndex;
            if (definition.StackBehaviour is not (StackingBehaviour.AddInstance or StackingBehaviour.RefreshDuration
                or StackingBehaviour.IgnoreIfInstanceExists))
                return 0;
            if (definition.StackBehaviour != StackingBehaviour.AddInstance)
            {
                int existingIndex = FindExistingEffect(effects, effectIndex);
                if (existingIndex >= 0)
                {
                    if (definition.StackBehaviour != StackingBehaviour.RefreshDuration)
                        return 0;
                    var existing = effects[existingIndex];
                    existing.RemainingDuration = evt.Payload.Effect.Duration;
                    effects[existingIndex] = existing;
                    return existing.InstanceID;
                }
            }

            var memory = new GameplayMemoryStore(context.Entities, context.Battle);
            ulong instanceID = memory.Create(GameplayMemoryScopeKind.Effect,
                ActionOrderPublication.RuntimeID(context.Entities, evt.Target), 0, ref definition.Memory);
            effects.Add(new ActiveEffect
            {
                EffectIndex = effectIndex,
                InstanceID = instanceID,
                Stacks = 1,
                Strength = evt.Payload.Effect.Strength,
                RemainingDuration = evt.Payload.Effect.Duration,
                IsPermanent = evt.Payload.Effect.IsPermanent,
                Source = evt.Source,
            });
            for (int i = 0; i < definition.BehaviourIndices.Length; i++)
            {
                int behaviour = definition.BehaviourIndices[i];
                if (behaviour < 0)
                    continue;
                int order = BehaviourRegistration.Register(context.Entities, context.Battle, evt.Target, behaviour,
                    new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = instanceID });
                memory.Bind(evt.Target, GameplayMemoryOperands.Binding("Effect"), instanceID, order);
            }
            return instanceID;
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
