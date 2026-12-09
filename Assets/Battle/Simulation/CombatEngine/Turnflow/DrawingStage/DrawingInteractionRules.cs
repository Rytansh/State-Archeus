using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.State;

namespace Archeus.Battle.Presentation.Input
{
    public static class DrawingInteractionRules
    {
        public static bool CanPlace(
            BattleSelection selection,
            CardPresentationState card,
            BattleSide side
        ) =>
            MatchesCharacter(selection, card, side, BattleSelectionKind.HandCard)
            && card.Location.Zone == CardPresentationZone.Hand;

        public static bool CanRetreat(
            BattleSelection selection,
            CardPresentationState card,
            BattleSide side
        ) =>
            MatchesCharacter(selection, card, side, BattleSelectionKind.FieldCharacter)
            && card.Location.TryGetFieldPosition(out var position)
            && IsAttackingForcePosition(position);

        public static bool CanUseSlot(
            BattleSide activeSide,
            BattleSide slotSide,
            FieldPosition position,
            bool occupied
        ) => activeSide == slotSide && !occupied && IsAttackingForcePosition(position);

        public static bool IsSameDrawingWindow(
            BattleVisibleState start,
            BattleVisibleState current
        ) =>
            start.State.BattleRuntimeID != 0
            && start.State.BattleRuntimeID == current.State.BattleRuntimeID
            && start.State.TurnNumber == current.State.TurnNumber
            && start.State.ActiveSide == current.State.ActiveSide
            && start.State.Phase == BattlePhase.Drawing
            && current.State.Phase == BattlePhase.Drawing
            && start.ActiveContextID != 0
            && start.ActiveContextID == current.ActiveContextID
            && start.PhaseEpoch == current.PhaseEpoch;

        private static bool MatchesCharacter(
            BattleSelection selection,
            CardPresentationState card,
            BattleSide side,
            BattleSelectionKind kind
        ) =>
            selection.Kind == kind
            && selection.RuntimeID != 0
            && selection.RuntimeID == card.RuntimeID
            && selection.Side == side
            && card.Side == side
            && selection.CardType == RuntimeCardType.Character
            && card.CardType == RuntimeCardType.Character;

        private static bool IsAttackingForcePosition(FieldPosition position) =>
            position == FieldPosition.AttackingForceSlot1
            || position == FieldPosition.AttackingForceSlot2
            || position == FieldPosition.AttackingForceSlot3;
    }
}
