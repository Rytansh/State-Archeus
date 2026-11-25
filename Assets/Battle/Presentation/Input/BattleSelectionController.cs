using System;
using System.Collections.Generic;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Archeus.Game.BattleLoading;
using Unity.Entities;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Archeus.Battle.Presentation.Input
{
    public sealed class BattleSelectionController : MonoBehaviour
    {
        [Header("Input Sources")]
        [SerializeField]
        private HandView sideAHand;

        [SerializeField]
        private HandView sideBHand;

        [SerializeField]
        private BattlefieldRaycaster battlefieldRaycaster;

        [Header("Presentation")]
        [SerializeField]
        private BattleSelectionPanelView handSelectionPanel;

        [SerializeField]
        private BattleSelectionPanelView fieldSelectionPanel;

        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        private BattleSelection selection;
        private CharacterPresenter selectedPresenter;

        private ulong selectedBattleID;
        private int selectedTurnNumber;
        private BattlePhase selectedPhase;
        private BattleSide selectedActiveSide;

        public bool HasSelection => !selection.IsNone;
        public BattleSelection CurrentSelection => selection;

        public bool DismissalSuppressed { get; private set; }

        public event Action<BattleSelection> SelectionChanged;

        private void OnEnable()
        {
            if (
                sideAHand == null
                || sideBHand == null
                || battlefieldRaycaster == null
                || handSelectionPanel == null
                || fieldSelectionPanel == null
                || launchCoordinator == null
            )
            {
                Debug.LogError("[Battle Selection] Missing required references.", this);

                enabled = false;
                return;
            }

            sideAHand.CardClicked += OnSideACardClicked;
            sideBHand.CardClicked += OnSideBCardClicked;

            battlefieldRaycaster.CharacterClicked += OnCharacterClicked;

            handSelectionPanel.CloseRequested += ClearSelection;
            fieldSelectionPanel.CloseRequested += ClearSelection;

            battlefieldRaycaster.BackgroundClicked += OnBackgroundClicked;
            battlefieldRaycaster.SlotClicked += OnSlotClickedForDismissal;

            ClearSelection();
        }

        private void OnDisable()
        {
            if (sideAHand != null)
                sideAHand.CardClicked -= OnSideACardClicked;

            if (sideBHand != null)
                sideBHand.CardClicked -= OnSideBCardClicked;

            if (battlefieldRaycaster != null)
            {
                battlefieldRaycaster.CharacterClicked -= OnCharacterClicked;
                battlefieldRaycaster.BackgroundClicked -= OnBackgroundClicked;
                battlefieldRaycaster.SlotClicked -= OnSlotClickedForDismissal;
            }

            if (handSelectionPanel != null)
                handSelectionPanel.CloseRequested -= ClearSelection;

            if (fieldSelectionPanel != null)
                fieldSelectionPanel.CloseRequested -= ClearSelection;

            ClearSelection();
        }

        private void Update()
        {
            HandleOutsideUIClick();

            if (!HasSelection)
                return;

            if (!TryReadSelectableBattle(out BattlePresentationState battle, out EntityManager em))
            {
                ClearSelection();
                return;
            }

            if (
                battle.BattleRuntimeID != selectedBattleID
                || battle.TurnNumber != selectedTurnNumber
                || battle.Phase != selectedPhase
                || battle.ActiveSide != selectedActiveSide
            )
            {
                ClearSelection();
                return;
            }

            if (
                !BattleInteractionMirror.TryGetCard(
                    em,
                    selection.RuntimeID,
                    out CardPresentationState card
                )
            )
            {
                ClearSelection();
                return;
            }

            if (!IsStillValid(card))
            {
                ClearSelection();
                return;
            }

            // Also handles a card moving to a different hand slot.
            if (selection.Kind == BattleSelectionKind.HandCard)
                RefreshHandHighlights();
        }

        private void OnSideACardClicked(uint runtimeID)
        {
            SelectHandCard(BattleSide.SideA, runtimeID);
        }

        private void OnSideBCardClicked(uint runtimeID)
        {
            SelectHandCard(BattleSide.SideB, runtimeID);
        }

        private void SelectHandCard(BattleSide side, uint runtimeID)
        {
            if (DismissalSuppressed)
                return;
            if (!TryReadSelectableBattle(out BattlePresentationState battle, out EntityManager em))
                return;

            if (battle.ActiveSide != side)
                return;

            if (!BattleInteractionMirror.TryGetCard(em, runtimeID, out CardPresentationState card))
                return;

            if (card.Side != side || card.Location.Zone != CardPresentationZone.Hand)
                return;

            var next = new BattleSelection(
                BattleSelectionKind.HandCard,
                card.RuntimeID,
                card.DefinitionID,
                card.Side,
                card.CardType
            );

            SetSelection(next, battle, null);
        }

        private void OnCharacterClicked(CharacterPresenter presenter)
        {
            if (DismissalSuppressed)
                return;
            if (presenter == null)
                return;

            if (!TryReadSelectableBattle(out BattlePresentationState battle, out EntityManager em))
                return;

            if (
                !BattleInteractionMirror.TryGetCard(
                    em,
                    presenter.RuntimeID,
                    out CardPresentationState card
                )
            )
                return;

            if (
                card.CardType != RuntimeCardType.Character
                || card.Location.Zone != CardPresentationZone.Field
            )
                return;

            var next = new BattleSelection(
                BattleSelectionKind.FieldCharacter,
                card.RuntimeID,
                card.DefinitionID,
                card.Side,
                card.CardType
            );

            SetSelection(next, battle, presenter);
        }

        private void SetSelection(
            BattleSelection next,
            BattlePresentationState battle,
            CharacterPresenter presenter
        )
        {
            if (
                HasSelection
                && selection.Kind == next.Kind
                && selection.RuntimeID == next.RuntimeID
                && selection.Side == next.Side
                && selectedBattleID == battle.BattleRuntimeID
            )
            {
                ClearSelection();
                return;
            }

            if (selectedPresenter != null)
                selectedPresenter.SetSelectionHighlighted(false);

            selection = next;
            selectedPresenter = presenter;

            selectedBattleID = battle.BattleRuntimeID;
            selectedTurnNumber = battle.TurnNumber;
            selectedPhase = battle.Phase;
            selectedActiveSide = battle.ActiveSide;

            if (selectedPresenter != null)
                selectedPresenter.SetSelectionHighlighted(true);

            RefreshHandHighlights();

            switch (selection.Kind)
            {
                case BattleSelectionKind.HandCard:
                    fieldSelectionPanel.Hide();
                    handSelectionPanel.Show(selection);
                    break;

                case BattleSelectionKind.FieldCharacter:
                    handSelectionPanel.Hide();
                    fieldSelectionPanel.Show(selection);
                    break;

                default:
                    handSelectionPanel.Hide();
                    fieldSelectionPanel.Hide();
                    break;
            }

            SelectionChanged?.Invoke(selection);
        }

        private bool IsStillValid(CardPresentationState card)
        {
            if (
                card.RuntimeID != selection.RuntimeID
                || card.Side != selection.Side
                || card.CardType != selection.CardType
            )
                return false;

            switch (selection.Kind)
            {
                case BattleSelectionKind.HandCard:
                    return card.Location.Zone == CardPresentationZone.Hand;

                case BattleSelectionKind.FieldCharacter:
                    return card.CardType == RuntimeCardType.Character
                        && card.Location.Zone == CardPresentationZone.Field
                        && selectedPresenter != null
                        && selectedPresenter.gameObject.activeInHierarchy;

                default:
                    return false;
            }
        }

        private bool TryReadSelectableBattle(
            out BattlePresentationState battle,
            out EntityManager em
        )
        {
            if (!BattleInteractionMirror.TryRead(launchCoordinator, out battle, out em))
                return false;

            return battle.Phase == BattlePhase.Drawing || battle.Phase == BattlePhase.Planning;
        }

        private void RefreshHandHighlights()
        {
            uint? sideASelection = null;
            uint? sideBSelection = null;

            if (selection.Kind == BattleSelectionKind.HandCard)
            {
                if (selection.Side == BattleSide.SideA)
                    sideASelection = selection.RuntimeID;
                else if (selection.Side == BattleSide.SideB)
                    sideBSelection = selection.RuntimeID;
            }

            if (sideAHand != null)
                sideAHand.SetSelectedCard(sideASelection);

            if (sideBHand != null)
                sideBHand.SetSelectedCard(sideBSelection);
        }

        public void ClearSelection()
        {
            if (HasSelection)
            {
                Debug.LogWarning(
                    $"[Selection] Clearing selection.\n" + System.Environment.StackTrace
                );
            }
            bool hadSelection = HasSelection;

            if (selectedPresenter != null)
                selectedPresenter.SetSelectionHighlighted(false);

            selectedPresenter = null;
            selection = default;
            DismissalSuppressed = false;

            selectedBattleID = 0;
            selectedTurnNumber = 0;
            selectedPhase = default;
            selectedActiveSide = default;

            RefreshHandHighlights();

            if (handSelectionPanel != null)
                handSelectionPanel.Hide();

            if (fieldSelectionPanel != null)
                fieldSelectionPanel.Hide();

            if (hadSelection)
                SelectionChanged?.Invoke(default);
        }

        private void HandleOutsideUIClick()
        {
            if (!HasSelection || DismissalSuppressed)
                return;

            Mouse mouse = Mouse.current;

            if (
                mouse == null
                || !mouse.leftButton.wasPressedThisFrame
                || EventSystem.current == null
            )
                return;

            if (!EventSystem.current.IsPointerOverGameObject())
                return;

            var pointer = new PointerEventData(EventSystem.current)
            {
                position = mouse.position.ReadValue(),
            };

            var results = new List<RaycastResult>();

            EventSystem.current.RaycastAll(pointer, results);

            // Find the topmost UI graphic, rather than
            // treating unrelated physics hits as UI.
            GameObject target = null;

            foreach (RaycastResult result in results)
            {
                if (result.module is GraphicRaycaster)
                {
                    target = result.gameObject;
                    break;
                }
            }

            if (target == null)
                return;

            // Clicking a card is relevant.
            // Its normal click event handles selection.
            if (target.GetComponentInParent<HandCardView>() != null)
                return;

            // Clicking an action button inside the hand-card
            // selection panel must not close it.
            Button button = target.GetComponentInParent<Button>();

            if (button != null && button.GetComponentInParent<BattleSelectionPanelView>() != null)
                return;

            // Everything else is an outside click.
            ClearSelection();
        }

        private void OnBackgroundClicked()
        {
            if (!DismissalSuppressed)
                ClearSelection();
        }

        private void OnSlotClickedForDismissal(BattleFieldSlotPresenter slot)
        {
            if (!DismissalSuppressed)
                ClearSelection();
        }

        public void SetDismissalSuppressed(bool suppressed)
        {
            DismissalSuppressed = suppressed && HasSelection;
        }
    }
}
