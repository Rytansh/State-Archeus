using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Resolvers;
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
            ref BattleContext ctx, out int index, out BehaviourReference instance, bool resuming = false)
        {
            index = -1;
            instance = default;
            if (request.OwnerDeathOrdinal != CharacterLifecycle.DeathOrdinal(ctx.Entities, request.Owner))
                return false;
            if (request.IsActionProgram)
                return !CharacterLifecycle.IsDead(ctx.Entities, request.Owner);
            if (!BehaviourRegistration.TryFind(ctx.Entities, request.Owner, request.RegistrationIndex, out index, out instance)
                || instance.Revision != request.RegistrationRevision || instance.BehaviourIndex != request.BehaviourIndex
                || !BehaviourRegistration.MatchesActivation(in instance, request.OwnerRuntimeID, request.RegistrationIndex, in evt))
                return false;

            ref var registry = ref ctx.BattleRegistryReference.Value;
            if ((uint)instance.BehaviourIndex >= (uint)registry.Behaviours.Length)
                return false;
            ref var definition = ref registry.Behaviours[instance.BehaviourIndex];
            if ((uint)request.TriggerIndex >= (uint)definition.Triggers.Length)
                return false;
            ref var trigger = ref definition.Triggers[request.TriggerIndex];
            return (resuming && request.EmissionContext.DeathAuthorizationOrdinal != 0)
                || BehaviourRegistration.MatchesLifecycle(ctx.Entities, request.Owner, trigger.OwnerLifecycle, in evt);
        }

        public static AbilityExecutionResult Execute(
            BehaviourExecutionRequest request, ref BattleEvent evt, ref BattleContext ctx,
            DynamicBuffer<BehaviourRuntimeState> stateBuffer, out AbilityExecutionFrame frame)
        {
            ref ContentBlobRegistry registry = ref ctx.BattleRegistryReference.Value;
            frame = default;
            if (!TryResolve(request, in evt, ref ctx, out int stateIndex, out var instance))
                return AbilityExecutionResult.Completed;
            int programIndex = request.ProgramIndex;
            var sourceSelection = GameplaySourceSelection.Owner;
            if (!request.IsActionProgram)
            {
                ref var trigger = ref registry.Behaviours[request.BehaviourIndex].Triggers[request.TriggerIndex];
                if (!BehaviourConditionEvaluator.EvaluateLiveMemory(request.Owner, request.OwnerRuntimeID,
                    request.RegistrationIndex, in instance, in evt, ref ctx, ref trigger))
                    return AbilityExecutionResult.Completed;
                programIndex = trigger.VMProgramIndex;
                sourceSelection = trigger.GameplaySource;
                if (trigger.OwnerLifecycle == OwnerLifecycleRequirement.OwnCommittedDeath
                    || (trigger.OwnerLifecycle != OwnerLifecycleRequirement.Alive
                        && CharacterLifecycle.IsDead(ctx.Entities, request.Owner)))
                    request.EmissionContext.DeathAuthorizationOrdinal = request.OwnerDeathOrdinal;
            }
            Entity inherited = evt.Type == BattleEventType.InterruptionOccurred
                ? evt.Payload.Interruption.OriginalSource : evt.ActionData.InheritedSource;
            Entity gameplaySource = sourceSelection switch
            {
                GameplaySourceSelection.EventSource => evt.Source,
                GameplaySourceSelection.EventTarget => evt.Target,
                GameplaySourceSelection.InheritedSource => inherited,
                _ => request.Owner,
            };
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
                GameplaySource = gameplaySource,
                DeathAuthorizationOrdinal = request.EmissionContext.DeathAuthorizationOrdinal,
                InstructionPointer = 0,
                StepsExecuted = 0,
                InheritedSource = inherited,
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
            return ExecuteFrame(ref frame, stateIndex, in instance, in request.EmissionContext, ref evt, ref ctx, stateBuffer);
        }

        private static AbilityExecutionResult ExecuteFrame(ref AbilityExecutionFrame frame, int stateIndex, in BehaviourReference instance,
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
                MemoryInstance = instance,
                ActionTotals = ctx.ActionTotals,
                OperationResults = ctx.OperationResults,
                CharacterReferences = ctx.CharacterReferences,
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
            ref BattleEvent evt, ref BattleContext ctx, DynamicBuffer<BehaviourRuntimeState> stateBuffer,
            int index, in BehaviourReference instance) =>
            ExecuteFrame(ref continuation.Frame, index, in instance,
                in continuation.BaseEmissionContext, ref evt, ref ctx, stateBuffer);
    }
}
