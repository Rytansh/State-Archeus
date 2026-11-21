using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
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
        private HandView handView;

        [Header("Battle")]
        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [SerializeField]
        private BattleSide controlledSide = BattleSide.SideA;

        [Header("Deployment Slots")]
        [SerializeField]
        private BattleFieldSlotPresenter[] fieldSlots;

        private bool choosingDeployment;

        private void OnEnable()
        {
            if (
                selectionController == null
                || handSelectionPanel == null
                || fieldSelectionPanel == null
                || battlefieldRaycaster == null
                || drawingControls == null
                || launchCoordinator == null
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

            if (handSelectionPanel != null && fieldSelectionPanel != null)
            {
                handSelectionPanel.ActionRequested -= OnPanelActionRequested;
                fieldSelectionPanel.ActionRequested -= OnPanelActionRequested;
            }

            if (battlefieldRaycaster != null)
                battlefieldRaycaster.SlotClicked -= OnSlotClicked;

            if (drawingControls != null)
            {
                drawingControls.ReplenishRequested -= OnReplenishRequested;
            }

            CancelDeployment();
        }

        private void Update()
        {
            if (!choosingDeployment)
                return;

            if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
            {
                CancelDeployment();
                return;
            }

            BattleSelection selection = selectionController.CurrentSelection;

            if (!IsValidHandCharacter(selection, em))
            {
                CancelDeployment();
                return;
            }

            RefreshSlotHighlights();
        }

        private void OnSelectionChanged(BattleSelection selection)
        {
            CancelDeployment();

            if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
                return;

            ConfigureActions(selection, em);
        }

        private void ConfigureActions(BattleSelection selection, EntityManager em)
        {
            handSelectionPanel.ConfigureActions(null);
            fieldSelectionPanel.ConfigureActions(null);

            if (IsValidHandCharacter(selection, em))
            {
                BattlePanelAction action = choosingDeployment
                    ? BattlePanelAction.CancelPlacement
                    : BattlePanelAction.Place;

                string label = choosingDeployment ? "Cancel Placement" : "Place Character";

                handSelectionPanel.ConfigureActions(new BattlePanelButton(action, label));

                return;
            }

            if (IsOwnFieldCharacter(selection, em))
            {
                fieldSelectionPanel.ConfigureActions(
                    new BattlePanelButton(BattlePanelAction.Retreat, "Retreat Character")
                );
            }
        }

        private void OnPanelActionRequested(BattlePanelAction action)
        {
            if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
                return;

            BattleSelection selection = selectionController.CurrentSelection;

            switch (action)
            {
                case BattlePanelAction.Place:
                {
                    if (!IsValidHandCharacter(selection, em))
                        return;

                    choosingDeployment = true;

                    selectionController.SetDismissalSuppressed(true);
                    handView.SetPlacementFocus(selection.RuntimeID);

                    RefreshSlotHighlights();
                    ConfigureActions(selection, em);
                    break;
                }

                case BattlePanelAction.CancelPlacement:
                {
                    CancelDeployment();
                    ConfigureActions(selection, em);
                    break;
                }

                case BattlePanelAction.Retreat:
                {
                    if (!IsOwnFieldCharacter(selection, em))
                        return;

                    if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
                        return;

                    gateway.RequestRetreatCard(
                        battle.BattleRuntimeID,
                        controlledSide,
                        selection.RuntimeID
                    );

                    // Do not move or hide the character here.
                    // The simulation validates the request.
                    break;
                }
            }
        }

        private void OnSlotClicked(BattleFieldSlotPresenter slot)
        {
            if (!choosingDeployment || !IsEligibleDeploymentSlot(slot))
                return;

            if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
            {
                CancelDeployment();
                return;
            }

            BattleSelection selection = selectionController.CurrentSelection;

            if (!IsValidHandCharacter(selection, em))
            {
                CancelDeployment();
                return;
            }

            if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
                return;

            gateway.RequestPlaceCard(
                battle.BattleRuntimeID,
                controlledSide,
                selection.RuntimeID,
                slot.Position
            );

            // Prevent duplicate submissions from extra clicks.
            // Keep the card selected until the mirror confirms
            // it has moved out of the hand.
            CancelDeployment();
            ConfigureActions(selection, em);
        }

        private void OnReplenishRequested()
        {
            if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
                return;

            if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
                return;

            gateway.RequestDrawCards(battle.BattleRuntimeID, controlledSide);
        }

        // private void OnRevertRequested()
        // {
        //     if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
        //         return;

        //     if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
        //         return;

        //     gateway.RequestEndDrawing(battle.BattleRuntimeID, controlledSide);

        //     CancelDeployment();
        //     selectionController.ClearSelection();
        // }

        // private void OnCommitRequested()
        // {
        //     if (!TryGetDrawingState(out BattlePresentationState battle, out EntityManager em))
        //         return;

        //     if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
        //         return;

        //     gateway.RequestEndDrawing(battle.BattleRuntimeID, controlledSide);

        //     CancelDeployment();
        //     selectionController.ClearSelection();
        // }

        private bool IsValidHandCharacter(BattleSelection selection, EntityManager em)
        {
            if (
                selection.Kind != BattleSelectionKind.HandCard
                || selection.Side != controlledSide
                || selection.CardType != RuntimeCardType.Character
            )
                return false;

            if (
                !BattleInteractionMirror.TryGetCard(
                    em,
                    selection.RuntimeID,
                    out CardPresentationState card
                )
            )
                return false;

            return card.Side == controlledSide
                && card.CardType == RuntimeCardType.Character
                && card.Location.Zone == CardPresentationZone.Hand;
        }

        private bool IsOwnFieldCharacter(BattleSelection selection, EntityManager em)
        {
            if (
                selection.Kind != BattleSelectionKind.FieldCharacter
                || selection.Side != controlledSide
            )
                return false;

            if (
                !BattleInteractionMirror.TryGetCard(
                    em,
                    selection.RuntimeID,
                    out CardPresentationState card
                )
            )
                return false;

            if (
                card.Side != controlledSide
                || card.CardType != RuntimeCardType.Character
                || !card.Location.TryGetFieldPosition(out FieldPosition position)
            )
                return false;

            // Lead characters cannot voluntarily retreat.
            return IsAttackingForcePosition(position);
        }

        private static bool IsAttackingForcePosition(FieldPosition position)
        {
            return position == FieldPosition.AttackingForceSlot1
                || position == FieldPosition.AttackingForceSlot2
                || position == FieldPosition.AttackingForceSlot3;
        }

        private bool IsEligibleDeploymentSlot(BattleFieldSlotPresenter slot)
        {
            if (
                slot == null
                || !slot.gameObject.activeInHierarchy
                || slot.Side != controlledSide
                || slot.IsOccupied
                || !IsAttackingForcePosition(slot.Position)
            )
                return false;

            // Only use the slots explicitly assigned to this side.
            bool authored = false;

            if (fieldSlots != null)
            {
                foreach (BattleFieldSlotPresenter candidate in fieldSlots)
                {
                    if (candidate == slot)
                    {
                        authored = true;
                        break;
                    }
                }
            }

            if (!authored)
                return false;

            Collider collider = slot.SelectionCollider;

            return collider != null && collider.enabled && collider.gameObject.activeInHierarchy;
        }

        private void RefreshSlotHighlights()
        {
            if (fieldSlots == null)
                return;

            foreach (BattleFieldSlotPresenter slot in fieldSlots)
            {
                if (slot != null)
                {
                    slot.SetHighlighted(choosingDeployment && IsEligibleDeploymentSlot(slot));
                }
            }
        }

        private void CancelDeployment()
        {
            choosingDeployment = false;

            if (selectionController != null)
                selectionController.SetDismissalSuppressed(false);

            if (handView != null)
                handView.SetPlacementFocus(null);

            if (fieldSlots == null)
                return;

            foreach (BattleFieldSlotPresenter slot in fieldSlots)
            {
                if (slot != null)
                    slot.SetHighlighted(false);
            }
        }

        private bool TryGetDrawingState(out BattlePresentationState battle, out EntityManager em)
        {
            if (!BattleInteractionMirror.TryRead(launchCoordinator, out battle, out em))
                return false;

            return battle.Phase == BattlePhase.Drawing && battle.ActiveSide == controlledSide;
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
