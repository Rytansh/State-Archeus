using System;
using System.Collections.Generic;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Archeus.Battle.Presentation.Input
{
    /// <summary>
    /// Semantic request for camera/stance UI; presentation implements it elsewhere.
    /// No camera transforms or combat rules belong in the input controller.
    /// </summary>
    public readonly struct PlanningTargetingRequest
    {
        public readonly uint SourceRuntimeID;
        public readonly ActionTargetMode TargetMode;
        public readonly string PresentationProfile;

        public PlanningTargetingRequest(
            uint sourceRuntimeID,
            ActionTargetMode targetMode,
            string presentationProfile
        )
        {
            SourceRuntimeID = sourceRuntimeID;
            TargetMode = targetMode;
            PresentationProfile = presentationProfile;
        }
    }

    /// <summary>
    /// Coordinates selection -> action offer -> target selection -> validated input request.
    /// It never reads SimulationWorld data or edits the authoritative action queue.
    /// </summary>
    public sealed class PlanningStageInputController : MonoBehaviour
    {
        [Header("Shared interaction")]
        [SerializeField]
        private BattleSelectionController selectionController;

        [SerializeField]
        private BattleSelectionPanelView fieldSelectionPanel;

        [SerializeField]
        private BattlefieldRaycaster battlefieldRaycaster;

        [Header("Battle")]
        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [SerializeField]
        private BattleSide controlledSide = BattleSide.SideA;

        [Header("Action offers (authoring-time MVP)")]
        [SerializeField]
        private PlanningActionCatalog actionCatalog;

        private readonly List<BattlePanelButton> buttons = new();
        private bool choosingTarget;
        private PendingAction pending;
        private ActionOrderSnapshot lastRenderedOrder;

        public event Action<PlanningTargetingRequest> TargetingStarted;
        public event Action TargetingEnded;

        private struct PendingAction
        {
            public ulong BattleID;
            public int TurnNumber;
            public uint ContextID;
            public uint PhaseEpoch;
            public uint SourceRuntimeID;
            public PlanningActionOption Offer;
        }

        private void OnEnable()
        {
            if (
                selectionController == null
                || fieldSelectionPanel == null
                || battlefieldRaycaster == null
                || launchCoordinator == null
                || actionCatalog == null
            )
            {
                Debug.LogError("[Planning Interaction] Missing required references.", this);
                enabled = false;
                return;
            }

            selectionController.SelectionChanged += OnSelectionChanged;
            fieldSelectionPanel.DetailedActionRequested += OnPanelActionRequested;
            battlefieldRaycaster.CharacterClicked += OnCharacterClicked;
            battlefieldRaycaster.BackgroundClicked += OnBackgroundClicked;

            OnSelectionChanged(selectionController.CurrentSelection);
        }

        private void OnDisable()
        {
            if (selectionController != null)
                selectionController.SelectionChanged -= OnSelectionChanged;
            if (fieldSelectionPanel != null)
                fieldSelectionPanel.DetailedActionRequested -= OnPanelActionRequested;
            if (battlefieldRaycaster != null)
            {
                battlefieldRaycaster.CharacterClicked -= OnCharacterClicked;
                battlefieldRaycaster.BackgroundClicked -= OnBackgroundClicked;
            }

            CancelTargeting(false);
            lastRenderedOrder = null;
        }

        private void Update()
        {
            if (
                !TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
                || !TryGetActionOrder(em, battle, out ActionOrderSnapshot order)
            )
            {
                CancelTargeting(false);
                lastRenderedOrder = null;
                return;
            }

            if (choosingTarget)
            {
                if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                {
                    CancelTargeting(true);
                    return;
                }

                BattleSelection selection = selectionController.CurrentSelection;
                if (
                    pending.BattleID != battle.BattleRuntimeID
                    || pending.TurnNumber != battle.TurnNumber
                    || pending.ContextID != order.ActiveContextID
                    || pending.PhaseEpoch != order.PhaseEpoch
                    || selection.RuntimeID != pending.SourceRuntimeID
                    || !CanSubmitFrom(selection, em, order)
                )
                {
                    CancelTargeting(false);
                    selectionController.ClearSelection();
                }
                return;
            }

            // The scheduler publishes a new ActionOrderSnapshot when its state changes.
            // Avoid rebuilding UI buttons every frame.
            if (!ReferenceEquals(order, lastRenderedOrder))
                ConfigureActions(selectionController.CurrentSelection, em, order);
        }

        private void OnSelectionChanged(BattleSelection selection)
        {
            // Selection may be cleared when the battle changes stages.
            CancelTargeting(false);
            if (
                !TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
                || !TryGetActionOrder(em, battle, out ActionOrderSnapshot order)
            )
                return;

            ConfigureActions(selection, em, order);
        }

        private void ConfigureActions(
            BattleSelection selection,
            EntityManager em,
            ActionOrderSnapshot order
        )
        {
            lastRenderedOrder = order;
            buttons.Clear();

            if (IsSelectableActor(selection, em, order))
            {
                bool hasAP = ActiveContextAP(order) > 0;
                for (int i = 0; i < actionCatalog.Count; i++)
                {
                    PlanningActionOption offer = actionCatalog.Get(i);
                    if (offer == null || !offer.AppliesTo(selection.DefinitionID))
                        continue;

                    // Transformation currently must execute IN planning, while the
                    // existing QueueAction command executes in attacking. Do not
                    // surface a button that would violate that gameplay contract.
                    if (offer.ActionType == CharacterActionType.Transformation)
                        continue;

                    buttons.Add(
                        new BattlePanelButton(
                            BattlePanelAction.PlanCharacterAction,
                            offer.Label,
                            payload: i,
                            enabled: hasAP
                        )
                    );
                }
            }

            fieldSelectionPanel.SetActions(buttons);
        }

        private void OnPanelActionRequested(BattlePanelButton button)
        {
            if (button.Action == BattlePanelAction.CancelTargeting)
            {
                CancelTargeting(true);
                return;
            }

            if (
                button.Action != BattlePanelAction.PlanCharacterAction
                || choosingTarget
                || button.Payload < 0
                || button.Payload >= actionCatalog.Count
            )
                return;

            if (
                !TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
                || !TryGetActionOrder(em, battle, out ActionOrderSnapshot order)
            )
                return;

            BattleSelection selection = selectionController.CurrentSelection;
            if (!CanSubmitFrom(selection, em, order))
                return;

            PlanningActionOption offer = actionCatalog.Get(button.Payload);
            if (
                offer == null
                || !offer.AppliesTo(selection.DefinitionID)
                || offer.ActionType == CharacterActionType.Transformation
            )
                return;

            pending = new PendingAction
            {
                BattleID = battle.BattleRuntimeID,
                TurnNumber = battle.TurnNumber,
                ContextID = order.ActiveContextID,
                PhaseEpoch = order.PhaseEpoch,
                SourceRuntimeID = selection.RuntimeID,
                Offer = offer,
            };

            switch (offer.TargetMode)
            {
                case ActionTargetMode.SingleEnemy:
                case ActionTargetMode.SingleAlly:
                    BeginTargeting();
                    break;

                case ActionTargetMode.Self:
                    Submit(pending.SourceRuntimeID);
                    break;

                case ActionTargetMode.AllEnemies:
                case ActionTargetMode.None:
                    Submit(0);
                    break;

                default:
                    Debug.LogWarning(
                        $"[Planning] Unsupported target mode: {offer.TargetMode}",
                        this
                    );
                    pending = default;
                    break;
            }
        }

        private void BeginTargeting()
        {
            Debug.Log("[Planning] Entering targeting mode.");
            choosingTarget = true;

            // Prevent the normal selection controller from replacing our source
            // with the clicked enemy/allied target.
            selectionController.SetDismissalSuppressed(true);

            fieldSelectionPanel.SetDetails(pending.Offer.Label, "Choose a target");
            buttons.Clear();
            buttons.Add(new BattlePanelButton(BattlePanelAction.CancelTargeting, "Cancel"));
            fieldSelectionPanel.SetActions(buttons);

            TargetingStarted?.Invoke(
                new PlanningTargetingRequest(
                    pending.SourceRuntimeID,
                    pending.Offer.TargetMode,
                    pending.Offer.PresentationProfile
                )
            );
        }

        private void OnCharacterClicked(CharacterPresenter clicked)
        {
            if (!choosingTarget || clicked == null)
                return;

            if (
                !TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
                || !TryGetActionOrder(em, battle, out ActionOrderSnapshot order)
                || pending.BattleID != battle.BattleRuntimeID
                || pending.TurnNumber != battle.TurnNumber
                || pending.ContextID != order.ActiveContextID
                || pending.PhaseEpoch != order.PhaseEpoch
                || !CanSubmitFrom(selectionController.CurrentSelection, em, order)
            )
            {
                CancelTargeting(false);
                selectionController.ClearSelection();
                return;
            }

            if (!IsValidTarget(clicked.RuntimeID, em, order, pending.Offer.TargetMode))
                return;

            Submit(clicked.RuntimeID);
        }

        private void OnBackgroundClicked()
        {
            if (choosingTarget)
                CancelTargeting(true);
        }

        public void CancelTargeting() => CancelTargeting(true);

        private void CancelTargeting(bool restorePanel)
        {
            if (!choosingTarget)
                return;

            choosingTarget = false;
            pending = default;
            selectionController.SetDismissalSuppressed(false);
            TargetingEnded?.Invoke();

            if (
                restorePanel
                && TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
                && TryGetActionOrder(em, battle, out ActionOrderSnapshot order)
            )
            {
                BattleSelection selection = selectionController.CurrentSelection;
                fieldSelectionPanel.Show(selection);
                ConfigureActions(selection, em, order);
            }
        }

        private void Submit(uint targetRuntimeID)
        {
            if (pending.Offer == null)
                return;

            if (!TryGetGateway(pending.BattleID, out BattleInputGateway gateway))
                return;

            gateway.RequestQueueAction(
                pending.BattleID,
                controlledSide,
                pending.SourceRuntimeID,
                targetRuntimeID,
                pending.Offer.ActionType,
                pending.Offer.DefinitionID
            );

            CancelTargeting(false);
            pending = default;
            selectionController.ClearSelection();
        }

        private bool IsSelectableActor(
            BattleSelection selection,
            EntityManager em,
            ActionOrderSnapshot order
        )
        {
            if (
                selection.Kind != BattleSelectionKind.FieldCharacter
                || selection.Side != controlledSide
                || selection.CardType != RuntimeCardType.Character
                || !BattleInteractionMirror.TryGetCard(
                    em,
                    selection.RuntimeID,
                    out CardPresentationState card
                )
                || card.Side != controlledSide
                || card.CardType != RuntimeCardType.Character
                || card.Location.Zone != CardPresentationZone.Field
                || !IsAlive(em, selection.RuntimeID)
                || order.Failure != SchedulerFailure.None
                || order.ActiveContextID == 0
                || !Contains(order.Actors, selection.RuntimeID)
            )
                return false;

            ActionOrderContextView context = ActiveContext(order);
            return context != null
                && (context.RestrictedActor == 0 || context.RestrictedActor == selection.RuntimeID);
        }

        private bool CanSubmitFrom(
            BattleSelection selection,
            EntityManager em,
            ActionOrderSnapshot order
        ) => IsSelectableActor(selection, em, order) && ActiveContextAP(order) > 0;

        private bool IsValidTarget(
            uint runtimeID,
            EntityManager em,
            ActionOrderSnapshot order,
            ActionTargetMode mode
        )
        {
            if (
                !BattleInteractionMirror.TryGetCard(em, runtimeID, out CardPresentationState card)
                || card.CardType != RuntimeCardType.Character
                || card.Location.Zone != CardPresentationZone.Field
                || !IsAlive(em, runtimeID)
            )
                return false;

            return mode switch
            {
                ActionTargetMode.SingleEnemy => card.Side != controlledSide
                    && Contains(order.Targets, runtimeID),
                ActionTargetMode.SingleAlly => card.Side == controlledSide
                    && Contains(order.Actors, runtimeID),
                _ => false,
            };
        }

        private static bool IsAlive(EntityManager em, uint runtimeID)
        {
            using var query = em.CreateEntityQuery(
                ComponentType.ReadOnly<CharacterPresentationState>()
            );
            using NativeArray<CharacterPresentationState> characters =
                query.ToComponentDataArray<CharacterPresentationState>(Allocator.Temp);
            foreach (CharacterPresentationState character in characters)
                if (character.RuntimeID == runtimeID)
                    return character.IsAlive;
            return false;
        }

        private static bool Contains(uint[] list, uint id)
        {
            if (list == null)
                return false;
            for (int i = 0; i < list.Length; i++)
                if (list[i] == id)
                    return true;
            return false;
        }

        private static ActionOrderContextView ActiveContext(ActionOrderSnapshot order)
        {
            if (order?.Contexts == null)
                return null;
            foreach (ActionOrderContextView context in order.Contexts)
                if (context.ContextID == order.ActiveContextID)
                    return context;
            return null;
        }

        private static int ActiveContextAP(ActionOrderSnapshot order) =>
            ActiveContext(order)?.RemainingAP ?? 0;

        private static bool TryGetActionOrder(
            EntityManager em,
            BattlePresentationState battle,
            out ActionOrderSnapshot order
        )
        {
            order = null;
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<ActionOrderMirror>());
            if (query.CalculateEntityCount() != 1)
                return false;

            ActionOrderMirror mirror = em.GetComponentObject<ActionOrderMirror>(
                query.GetSingletonEntity()
            );
            order = mirror.State;
            return order != null && order.BattleID == battle.BattleRuntimeID;
        }

        private bool TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
        {
            if (!BattleInteractionMirror.TryRead(launchCoordinator, out battle, out em))
                return false;
            return battle.Phase == BattlePhase.Planning && battle.ActiveSide == controlledSide;
        }

        private static bool TryGetGateway(ulong battleID, out BattleInputGateway gateway)
        {
            gateway = null;
            WorldContext context = RunBootstrap.RootContext;
            if (context == null || !context.TryResolve(out gateway))
            {
                Debug.LogError("[Planning Interaction] BattleInputGateway unavailable.");
                return false;
            }
            return gateway.IsBattleInputAllowed(battleID);
        }
    }
}
