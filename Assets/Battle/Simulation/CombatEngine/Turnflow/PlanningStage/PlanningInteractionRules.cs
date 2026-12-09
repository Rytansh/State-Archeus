using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;

namespace Archeus.Battle.Presentation.Input
{
    // Presentation input guards, not gameplay authority. Simulation owns action legality.
    public static class PlanningInteractionRules
    {
        public static BattleVisibleState Window(BattlePresentationState battle, ActionOrderSnapshot order) =>
            new BattleVisibleState { State = battle, ActiveContextID = order.ActiveContextID, PhaseEpoch = order.PhaseEpoch };

        public static bool IsSamePlanningWindow(BattleVisibleState start, BattleVisibleState current) =>
            start.State.BattleRuntimeID != 0
            && start.State.BattleRuntimeID == current.State.BattleRuntimeID
            && start.State.TurnNumber == current.State.TurnNumber
            && start.State.ActiveSide == current.State.ActiveSide
            && start.State.Phase == BattlePhase.Planning
            && current.State.Phase == BattlePhase.Planning
            && start.ActiveContextID != 0
            && start.ActiveContextID == current.ActiveContextID
            && start.PhaseEpoch == current.PhaseEpoch;

        public static bool CanPlanSource(BattleSelection selection, CardPresentationState card, BattleSide side) =>
            selection.Kind == BattleSelectionKind.FieldCharacter
            && selection.RuntimeID != 0 && selection.RuntimeID == card.RuntimeID
            && selection.Side == side && card.Side == side
            && selection.CardType == RuntimeCardType.Character
            && card.CardType == RuntimeCardType.Character
            && card.Location.Zone == CardPresentationZone.Field;

        public static bool TryResolveEditableIndex(ActionOrderSnapshot order, ActionOrderSnapshot rendered,
            ActionOrderContextView context, uint queueID, out int index)
        {
            index = -1;
            if (order == null || !ReferenceEquals(order, rendered)
                || order.Failure != SchedulerFailure.None || order.ActiveContextID == 0
                || context == null || context.ContextID != order.ActiveContextID
                || context.Status != AttackingStageExecutionStatus.Active || queueID == 0)
                return false;
            for (int i = 0; i < context.Pending.Length; i++)
            {
                var item = context.Pending[i];
                if (item.QueueActionID != queueID) continue;
                if (item.Origin != ActionOrigin.PlayerPlanned) return false;
                index = i;
                return true;
            }
            return false;
        }
    }
}
