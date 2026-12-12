using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Archeus.Core.Debugging;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public static class AbilityInterpreterTooling
    {
        public static bool TryBeginGameplayOperation(
            in AbilityInstruction instruction,
            ref AbilityExecutionFrame frame,
            ref AbilityExecutionContext context,
            out EventEmissionContext operationContext,
            out uint operationID)
        {
            operationContext = context.EmissionContext;
            operationID = EventExecutionData.InvalidOperationID;
            AbilityInstructionFlags flags = instruction.Flags;
            if ((flags & AbilityInstructionFlags.GameplayOperation) == 0) return false;
            bool hasTarget = false;
            foreach (Entity target in frame.Targets)
                if (CanAffectTarget(in context, target, instruction.Opcode))
                {
                    hasTarget = true;
                    break;
                }
            if (!hasTarget) return false;
            operationID = OperationIDAllocator.Allocate(context.OperationCounter, context.CausalScopes, ref operationContext.Validity);
            if (operationID == EventExecutionData.InvalidOperationID)
            {
                ActionQueueService.Fail(context.Entities, context.Battle, SchedulerFailure.IdentityExhausted);
                frame.Faulted = true;
                return false;
            }
            bool isDirectActionOperation = operationContext.ActionData.HasActionContext
                && operationContext.ExecutionData.OperationID == EventExecutionData.InvalidOperationID;
            if (operationContext.ActionData.HasActionContext)
            {
                operationContext.ActionData.ActionResultGroupIndex = ActionResultGroupAllocator.Allocate(
                    operationContext.ActionData.ActionExecutionID, context.ActionExecutionStates);
            }
            if (isDirectActionOperation && (flags & AbilityInstructionFlags.StartsActionHit) != 0)
            {
                operationContext.ActionData.HitIndex = ActionHitIndexAllocator.Allocate(
                    operationContext.ActionData.ActionExecutionID, context.ActionExecutionStates);
            }
            operationContext.ExecutionData.OperationID = operationID;
            return true;
        }

        public static bool CanAffectTarget(in AbilityExecutionContext context, Entity target, AbilityOpcode opcode)
        {
            if (!BattlefieldQueries.Belongs(context.Entities, target, context.Battle))
                return false;
            bool dead = CharacterLifecycle.IsDead(context.Entities, target);
            return opcode == AbilityOpcode.Revive ? dead : !dead;
        }

        public static void SelectTargets(ref AbilityExecutionFrame frame, ref AbilityExecutionContext context,
            TargetSelectionType type)
        {
            frame.Targets.Clear();
            switch (type)
            {
                case TargetSelectionType.PrimaryTarget:
                    if (frame.Target != Entity.Null) frame.Targets.Add(frame.Target);
                    break;
                case TargetSelectionType.Self:
                    if (frame.BehaviourOwner != Entity.Null) frame.Targets.Add(frame.BehaviourOwner);
                    break;
                case TargetSelectionType.AllEnemies:
                    SelectTeamTargets(ref frame, ref context, false);
                    break;
                case TargetSelectionType.AllAllies:
                    SelectTeamTargets(ref frame, ref context, true);
                    break;
            }
        }

        private static void SelectTeamTargets(ref AbilityExecutionFrame frame, ref AbilityExecutionContext context,
            bool selectSameTeam)
        {
            if (!BattlefieldQueries.TryCollectLivingCombatants(context.Entities, context.Battle,
                frame.BehaviourOwner, selectSameTeam, ref frame.Targets))
            {
                frame.Faulted = true;
                Logging.Warn(LogCategory.VM, "VM target selection failed: invalid reference/roster or target capacity exceeded.");
            }
        }

        public static void SortTargets(ref AbilityExecutionFrame frame, EntityManager em) =>
            BattlefieldQueries.SortByRuntimeID(em, ref frame.Targets);
    }
}
