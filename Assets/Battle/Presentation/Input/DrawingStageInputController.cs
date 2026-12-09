using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Systems.Presentation;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Presentation.Input
{
    public sealed class DrawingStageInputController : MonoBehaviour
    {
        [Header("Shared Interaction")]
        [SerializeField]
        private BattleSelectionController selectionController;

        [SerializeField]
        private BattleSelectionPanelView handSelectionPanel;

        [SerializeField]
        private BattleSelectionPanelView fieldSelectionPanel;

        [SerializeField]
        private BattlefieldRaycaster battlefieldRaycaster;

        [SerializeField]
        private DrawingStageControlsView drawingControls;

        [SerializeField]
        private BattleUIView battleUIView;

        [Header("Battle")]
        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [Header("Deployment Slots (Both Sides)")]
        [SerializeField]
        private BattleFieldSlotPresenter[] fieldSlots;

        // A placement operation belongs to the window and hand that initiated it.
        private bool choosingDeployment;
        private BattleVisibleState placementWindow;
        private uint placementCardID;
        private HandView focusedHand;

        private void OnEnable()
        {
            if (
                selectionController == null
                || handSelectionPanel == null
                || fieldSelectionPanel == null
                || battlefieldRaycaster == null
                || drawingControls == null
                || launchCoordinator == null
                || battleUIView == null
            )
            {
                Debug.LogError("[Drawing Interaction] Missing references.", this);
                enabled = false;
                return;
            }

            selectionController.SelectionChanged += OnSelectionChanged;
            handSelectionPanel.ActionRequested += OnPanelActionRequested;
            fieldSelectionPanel.ActionRequested += OnPanelActionRequested;
            battlefieldRaycaster.SlotClicked += OnSlotClicked;
            drawingControls.ReplenishRequested += OnReplenishRequested;
            OnSelectionChanged(selectionController.CurrentSelection);
        }

        private void OnDisable()
        {
            if (selectionController != null)
                selectionController.SelectionChanged -= OnSelectionChanged;
            if (handSelectionPanel != null)
                handSelectionPanel.ActionRequested -= OnPanelActionRequested;
            if (fieldSelectionPanel != null)
                fieldSelectionPanel.ActionRequested -= OnPanelActionRequested;
            if (battlefieldRaycaster != null)
                battlefieldRaycaster.SlotClicked -= OnSlotClicked;
            if (drawingControls != null)
                drawingControls.ReplenishRequested -= OnReplenishRequested;
            CancelDeployment();
        }

        private void Update()
        {
            if (!choosingDeployment)
                return;

            if (
                !TryGetDrawingState(out var window, out var em)
                || !IsPlacementStillValid(window, em)
            )
            {
                CancelInvalidPlacement();
                return;
            }

            RefreshSlotHighlights(window.State.ActiveSide);
        }

        private void OnSelectionChanged(BattleSelection selection)
        {
            CancelDeployment();
            if (!TryGetDrawingState(out var window, out var em))
                return;
            ConfigureActions(selection, em, window.State.ActiveSide);
        }

        private void ConfigureActions(BattleSelection selection, EntityManager em, BattleSide side)
        {
            handSelectionPanel.ConfigureActions(null);
            fieldSelectionPanel.ConfigureActions(null);

            if (IsValidHandCharacter(selection, em, side))
            {
                BattlePanelAction action = choosingDeployment
                    ? BattlePanelAction.CancelPlacement
                    : BattlePanelAction.Place;
                string label = choosingDeployment ? "Cancel Placement" : "Place Character";
                handSelectionPanel.ConfigureActions(new BattlePanelButton(action, label));
                return;
            }

            if (IsOwnFieldCharacter(selection, em, side))
            {
                fieldSelectionPanel.ConfigureActions(
                    new BattlePanelButton(BattlePanelAction.Retreat, "Retreat Character")
                );
            }
        }

        private void OnPanelActionRequested(BattlePanelAction action)
        {
            if (!TryGetDrawingState(out var window, out var em))
            {
                if (choosingDeployment)
                    CancelInvalidPlacement();
                return;
            }

            BattlePresentationState battle = window.State;
            BattleSide side = battle.ActiveSide;
            BattleSelection selection = selectionController.CurrentSelection;

            if (choosingDeployment && !IsPlacementStillValid(window, em))
            {
                CancelInvalidPlacement();
                return;
            }

            switch (action)
            {
                case BattlePanelAction.Place:
                    if (choosingDeployment || !IsValidHandCharacter(selection, em, side))
                        return;
                    if (
                        !battleUIView.TryGetPlayer(side, out PlayerView player)
                        || player.Hand == null
                    )
                        return;

                    focusedHand = player.Hand;
                    placementWindow = window;
                    placementCardID = selection.RuntimeID;
                    choosingDeployment = true;
                    selectionController.SetDismissalSuppressed(true);
                    focusedHand.SetPlacementFocus(placementCardID);
                    RefreshSlotHighlights(side);
                    ConfigureActions(selection, em, side);
                    break;

                case BattlePanelAction.CancelPlacement:
                    CancelDeployment();
                    ConfigureActions(selection, em, side);
                    break;

                case BattlePanelAction.Retreat:
                    if (choosingDeployment || !IsOwnFieldCharacter(selection, em, side))
                        return;
                    if (!TryGetGateway(battle.BattleRuntimeID, out var gateway))
                        return;
                    gateway.RequestRetreatCard(battle.BattleRuntimeID, side, selection.RuntimeID);
                    break;
            }
        }

        private void OnSlotClicked(BattleFieldSlotPresenter slot)
        {
            if (!choosingDeployment)
                return;

            if (
                !TryGetDrawingState(out var window, out var em)
                || !IsPlacementStillValid(window, em)
            )
            {
                CancelInvalidPlacement();
                return;
            }

            BattlePresentationState battle = window.State;
            BattleSide side = battle.ActiveSide;
            if (!IsEligibleDeploymentSlot(slot, side))
                return;
            if (!TryGetGateway(battle.BattleRuntimeID, out var gateway))
                return;

            BattleSelection selection = selectionController.CurrentSelection;
            gateway.RequestPlaceCard(battle.BattleRuntimeID, side, placementCardID, slot.Position);
            CancelDeployment();
            ConfigureActions(selection, em, side);
        }

        private void OnReplenishRequested()
        {
            if (!TryGetDrawingState(out var window, out _))
                return;
            BattlePresentationState battle = window.State;
            if (!TryGetGateway(battle.BattleRuntimeID, out var gateway))
                return;
            gateway.RequestDrawCards(battle.BattleRuntimeID, battle.ActiveSide);
        }

        private static bool IsValidHandCharacter(
            BattleSelection selection,
            EntityManager em,
            BattleSide side
        ) =>
            BattleInteractionMirror.TryGetCard(em, selection.RuntimeID, out var card)
            && DrawingInteractionRules.CanPlace(selection, card, side);

        private static bool IsOwnFieldCharacter(
            BattleSelection selection,
            EntityManager em,
            BattleSide side
        ) =>
            BattleInteractionMirror.TryGetCard(em, selection.RuntimeID, out var card)
            && DrawingInteractionRules.CanRetreat(selection, card, side);

        private bool IsPlacementStillValid(BattleVisibleState window, EntityManager em)
        {
            BattleSelection selection = selectionController.CurrentSelection;
            return DrawingInteractionRules.IsSameDrawingWindow(placementWindow, window)
                && focusedHand != null
                && selection.RuntimeID == placementCardID
                && IsValidHandCharacter(selection, em, window.State.ActiveSide);
        }

        private bool IsEligibleDeploymentSlot(BattleFieldSlotPresenter slot, BattleSide side)
        {
            if (
                slot == null
                || !slot.gameObject.activeInHierarchy
                || !DrawingInteractionRules.CanUseSlot(
                    side,
                    slot.Side,
                    slot.Position,
                    slot.IsOccupied
                )
            )
                return false;

            // Only scene-authored slots in the shared whitelist are interactive.
            if (fieldSlots == null || System.Array.IndexOf(fieldSlots, slot) < 0)
                return false;

            Collider collider = slot.SelectionCollider;
            return collider != null && collider.enabled && collider.gameObject.activeInHierarchy;
        }

        private void RefreshSlotHighlights(BattleSide side)
        {
            if (fieldSlots == null)
                return;
            foreach (BattleFieldSlotPresenter slot in fieldSlots)
                if (slot != null)
                    slot.SetHighlighted(choosingDeployment && IsEligibleDeploymentSlot(slot, side));
        }

        private void CancelInvalidPlacement()
        {
            uint abandonedCardID = placementCardID;
            CancelDeployment();
            // Do not clear an unrelated selection belonging to a new interaction.
            if (
                selectionController != null
                && selectionController.CurrentSelection.Kind == BattleSelectionKind.HandCard
                && selectionController.CurrentSelection.RuntimeID == abandonedCardID
            )
                selectionController.ClearSelection();
        }

        private void CancelDeployment()
        {
            bool ownedPlacement = choosingDeployment || focusedHand != null;
            choosingDeployment = false;
            placementWindow = default;
            placementCardID = 0;

            // Reset the hand that actually initiated placement, not the new active hand.
            if (focusedHand != null)
                focusedHand.SetPlacementFocus(null);
            focusedHand = null;

            // Do not release another controller's targeting/dismissal lock.
            if (!ownedPlacement)
                return;
            if (selectionController != null)
                selectionController.SetDismissalSuppressed(false);
            if (fieldSlots != null)
                foreach (BattleFieldSlotPresenter slot in fieldSlots)
                    if (slot != null)
                        slot.SetHighlighted(false);
        }

        private bool TryGetDrawingState(out BattleVisibleState window, out EntityManager em)
        {
            window = default;
            if (
                !BattleInteractionMirror.TryRead(launchCoordinator, out var battle, out em)
                || battle.Phase != BattlePhase.Drawing
                || (battle.ActiveSide != BattleSide.SideA && battle.ActiveSide != BattleSide.SideB)
            )
                return false;

            // TryRead has already checked the authoritative and visible context/epoch agree.
            ActionOrderSnapshot order = ActionOrderMirrorAccess.Get(em).State;
            if (
                order == null
                || order.BattleID != battle.BattleRuntimeID
                || order.ActiveContextID == 0
            )
                return false;

            window = new BattleVisibleState
            {
                State = battle,
                ActiveContextID = order.ActiveContextID,
                PhaseEpoch = order.PhaseEpoch,
            };
            return true;
        }

        private static bool TryGetGateway(ulong battleID, out BattleInputGateway gateway)
        {
            gateway = null;
            WorldContext context = RunBootstrap.RootContext;
            if (context == null || !context.TryResolve<BattleInputGateway>(out gateway))
            {
                Debug.LogError("[Drawing Interaction] BattleInputGateway unavailable.");
                return false;
            }
            return gateway.IsBattleInputAllowed(battleID);
        }
    }
}
