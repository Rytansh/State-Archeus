using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Archeus.Content.Blobs;
using Archeus.Content.Registries;
using Archeus.Core.Debugging;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public static class BehaviourExecutor
    {
        internal static bool TryResolve(BehaviourExecutionRequest request, in BattleEvent evt,
            ref BattleContext ctx, out int index, bool resuming = false)
        {
            index = -1;
            if (request.IsActionProgram)
                return !Archeus.Battle.Events.Resolvers.CharacterLifecycle.IsDead(ctx.Entities, request.Owner);
            if (!BehaviourRegistration.TryFind(ctx.Entities, request.Owner, request.RegistrationIndex, out index, out var instance)
                || instance.Revision != request.RegistrationRevision || instance.BehaviourIndex != request.BehaviourIndex
                || !BehaviourRegistration.MatchesActivation(in instance, request.OwnerRuntimeID, request.RegistrationIndex, in evt))
                return false;

            ref var definition = ref ctx.BattleRegistryReference.Value.Behaviours[instance.BehaviourIndex];
            ref var trigger = ref definition.Triggers[request.TriggerIndex];
            return (resuming && request.EmissionContext.AllowDeadExecution)
                || BehaviourRegistration.MatchesLifecycle(ctx.Entities, request.Owner, trigger.OwnerLifecycle, in evt);
        }

        public static AbilityExecutionResult Execute(
            BehaviourExecutionRequest request, ref BattleEvent evt, ref BattleContext ctx,
            DynamicBuffer<BehaviourRuntimeState> stateBuffer, out AbilityExecutionFrame frame)
        {
            ref ContentBlobRegistry registry = ref ctx.BattleRegistryReference.Value;
            frame = default;
            if (!TryResolve(request, in evt, ref ctx, out int stateIndex))
                return AbilityExecutionResult.Completed;
            if (!request.IsActionProgram)
            {
                ref var trigger = ref registry.Behaviours[request.BehaviourIndex].Triggers[request.TriggerIndex];
                if (!BehaviourConditionEvaluator.EvaluateLiveMemory(request.Owner, request.RegistrationIndex,
                    in evt, ref ctx, ref trigger))
                    return AbilityExecutionResult.Completed;
            }
            int programIndex;
            if (request.IsActionProgram)
                programIndex = request.ProgramIndex;
            else
            {
                ref BehaviourDefinitionBlob behaviour = ref registry.Behaviours[request.BehaviourIndex];
                programIndex = behaviour.Triggers[request.TriggerIndex].VMProgramIndex;
            }
            if (programIndex < 0 || programIndex >= registry.AbilityPrograms.Length)
            {
                Logging.Warn(LogCategory.Event, $"Invalid VM program index {programIndex}. AbilityPrograms.Length={registry.AbilityPrograms.Length}");
                return AbilityExecutionResult.Aborted;
            }
            frame = new AbilityExecutionFrame
            {
                ProgramIndex = programIndex,
                BehaviourOwner = request.Owner,
                Source = request.Source,
                Target = request.Target,
                GameplaySource = request.EmissionContext.AllowDeadExecution || request.WaitForBoundary != 0
                    || evt.Type is Archeus.Battle.Data.Events.BattleEventType.EntityKilled
                        or Archeus.Battle.Data.Events.BattleEventType.EntityRevived
                        ? request.Owner : request.Source,
                InstructionPointer = 0,
                StepsExecuted = 0,
                InheritedSource = evt.Type == Archeus.Battle.Data.Events.BattleEventType.InterruptionOccurred
                    ? evt.Payload.Interruption.OriginalSource : evt.ActionData.InheritedSource,
                Phase = request.Phase,
                ControlPriority = request.Priority,
                ControlOwnerID = request.OwnerRuntimeID,
                ControlRegistration = request.RegistrationIndex,
                ControlTrigger = request.TriggerIndex,
            };
            if (request.Target != Entity.Null) frame.Targets.Add(request.Target);
            if (request.IsActionProgram)
            {
                int execution = ActionResolution.Find(ctx.ActionExecutionStates, evt.ActionData.ActionExecutionID);
                if (execution >= 0 && ctx.ActionExecutionStates[execution].Action.TargetMode == ActionTargetMode.AllEnemies)
                {
                    if (!BattlefieldQueries.TryCollectLivingCombatants(ctx.Entities, ctx.Battle,
                        request.Source, false, ref frame.Targets))
                    {
                        Logging.Warn(LogCategory.VM, "Initial AoE target selection failed.");
                        return AbilityExecutionResult.Aborted;
                    }
                }
            }
            AbilityInterpreterTooling.SortTargets(ref frame, ctx.Entities);
            return ExecuteFrame(ref frame, stateIndex, in request.EmissionContext, ref evt, ref ctx, stateBuffer);
        }

        private static AbilityExecutionResult ExecuteFrame(ref AbilityExecutionFrame frame, int stateIndex,
            in EventEmissionContext emissionContext, ref BattleEvent evt, ref BattleContext ctx,
            DynamicBuffer<BehaviourRuntimeState> stateBuffer)
        {
            AbilityExecutionContext context = new AbilityExecutionContext
            {
                ChainedEventQueue = ctx.ChainedEventQueue,
                CharacterStatsLookup = ctx.StatsLookup,
                ContentRegistry = ctx.BattleRegistryReference,
                ActionExecutionStates = ctx.ActionExecutionStates,
                OperationCounter = ctx.OperationCounter,
                CausalScopes = ctx.CausalScopes,
                StateBuffer = stateBuffer,
                StateIndex = stateIndex,
                Memory = new GameplayMemoryStore(ctx.Entities, ctx.Battle),
                InstanceMemoryScope = stateIndex >= 0
                    ? ctx.Entities.GetBuffer<BehaviourReference>(frame.BehaviourOwner, true)[stateIndex].MemoryScope : 0,
                ActionDamage = ctx.ActionDamage,
                CommittedOperations = ctx.CommittedOperations,
                EffectLookup = ctx.EffectLookup,
                TeamLookup = ctx.TeamLookup,
                CurrentHealthLookup = ctx.HealthLookup,
                EmissionContext = emissionContext,
                Entities = ctx.Entities,
                Battle = ctx.Battle,
            };
            return AbilityInterpreter.Execute(ref frame, ref context, ref evt);
        }

        public static AbilityExecutionResult Resume(ref AbilityExecutionContinuation continuation,
            ref BattleEvent evt, ref BattleContext ctx, DynamicBuffer<BehaviourRuntimeState> stateBuffer)
        {
            if (!TryResolve(continuation.Request, in evt, ref ctx, out int index, resuming: true))
                return AbilityExecutionResult.Completed;
            return ExecuteFrame(ref continuation.Frame, index,
                in continuation.BaseEmissionContext, ref evt, ref ctx, stateBuffer);
        }
    }
}
