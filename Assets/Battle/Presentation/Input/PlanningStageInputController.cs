using System;
using System.Collections.Generic;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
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

        private readonly List<BattlePanelButton> buttons = new();
        private bool choosingTarget;
        private PendingAction pending;
        private ActionOrderSnapshot lastRenderedOrder;
        private BattleVisibleState lastRenderedWindow;

        public event Action<PlanningTargetingRequest> TargetingStarted;
        public event Action TargetingEnded;

        // Zero means no manually selected primary target. AoE target highlights
        // can be derived by a visual presenter from TargetingStarted + mirror.
        public event Action<uint> TargetSelectionChanged;
        public bool IsPreviewActive => choosingTarget;
        public uint SelectedTargetRuntimeID => pending.TargetRuntimeID;

        private struct PendingAction
        {
            public BattleVisibleState Window;
            public uint SourceRuntimeID;
            public uint TargetRuntimeID;
            public PlanningActionOffer Offer;
        }

        private void OnEnable()
        {
            if (
                selectionController == null
                || fieldSelectionPanel == null
                || battlefieldRaycaster == null
                || launchCoordinator == null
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
                bool wasTargeting = choosingTarget;
                CancelTargeting(false);
                if (wasTargeting)
                    selectionController.ClearSelection();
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
                    !PlanningInteractionRules.IsSamePlanningWindow(
                        pending.Window, PlanningInteractionRules.Window(battle, order))
                    || selection.RuntimeID != pending.SourceRuntimeID
                    || !IsOwnFieldSource(selection, em, battle.ActiveSide)
                    || !TryRefreshPendingOffer(order)
                )
                {
                    CancelTargeting(false);
                    selectionController.ClearSelection();
                    return;
                }

                // Invalidate a previously selected target if state changes.
                if (
                    RequiresPrimaryTarget(pending.Offer.TargetMode)
                    && pending.TargetRuntimeID != 0
                    && !pending.Offer.AllowsTarget(pending.TargetRuntimeID)
                )
                {
                    pending.TargetRuntimeID = 0;
                    RefreshPreview();
                    TargetSelectionChanged?.Invoke(0);
                }
                return;
            }

            // The scheduler publishes a new ActionOrderSnapshot when its state changes.
            // Avoid rebuilding UI buttons every frame.
            if (!ReferenceEquals(order, lastRenderedOrder)
                || !PlanningInteractionRules.IsSamePlanningWindow(
                    lastRenderedWindow, PlanningInteractionRules.Window(battle, order)))
                ConfigureActions(selectionController.CurrentSelection, em, battle, order);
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

            ConfigureActions(selection, em, battle, order);
        }

        private void ConfigureActions(
            BattleSelection selection,
            EntityManager em,
            BattlePresentationState battle,
            ActionOrderSnapshot order
        )
        {
            lastRenderedOrder = order;
            lastRenderedWindow = PlanningInteractionRules.Window(battle, order);
            buttons.Clear();

            if (IsOwnFieldSource(selection, em, battle.ActiveSide))
            {
                for (int i = 0; i < order.Offers.Length; i++)
                {
                    PlanningActionOffer offer = order.Offers[i];
                    if (offer.SourceRuntimeID != selection.RuntimeID)
                        continue;
                    buttons.Add(
                        new BattlePanelButton(
                            BattlePanelAction.PlanCharacterAction,
                            GetLabel(offer),
                            payload: i,
                            enabled: offer.Enabled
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

            if (button.Action == BattlePanelAction.ConfirmTargeting)
            {
                ConfirmTargeting();
                return;
            }

            if (
                button.Action != BattlePanelAction.PlanCharacterAction
                || choosingTarget
                || button.Payload < 0
            )
                return;

            if (
                !TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
                || !TryGetActionOrder(em, battle, out ActionOrderSnapshot order)
            )
                return;

            BattleSelection selection = selectionController.CurrentSelection;
            // The payload is an index into the exact snapshot rendered by the menu.
            // A new snapshot can reorder offers, so never reinterpret a stale index.
            if (!ReferenceEquals(order, lastRenderedOrder)
                || !PlanningInteractionRules.IsSamePlanningWindow(
                    lastRenderedWindow, PlanningInteractionRules.Window(battle, order)))
            {
                ConfigureActions(selection, em, battle, order);
                return;
            }
            if (
                !IsOwnFieldSource(selection, em, battle.ActiveSide)
                || button.Payload >= order.Offers.Length
            )
                return;
            PlanningActionOffer offer = order.Offers[button.Payload];
            if (!offer.Enabled || offer.SourceRuntimeID != selection.RuntimeID)
                return;

            pending = new PendingAction
            {
                Window = PlanningInteractionRules.Window(battle, order),
                SourceRuntimeID = selection.RuntimeID,
                Offer = offer,
            };

            switch (offer.TargetMode)
            {
                case ActionTargetMode.SingleEnemy:
                case ActionTargetMode.SingleAlly:
                case ActionTargetMode.AllEnemies:
                case ActionTargetMode.None:
                    BeginTargeting();
                    break;

                case ActionTargetMode.Self:
                    pending.TargetRuntimeID = pending.SourceRuntimeID;
                    BeginTargeting();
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

        private static bool RequiresPrimaryTarget(ActionTargetMode mode) =>
            mode == ActionTargetMode.SingleEnemy || mode == ActionTargetMode.SingleAlly;

        private void BeginTargeting()
        {
            choosingTarget = true;
            selectionController.SetDismissalSuppressed(true);
            RefreshPreview();

            TargetingStarted?.Invoke(
                new PlanningTargetingRequest(
                    pending.SourceRuntimeID,
                    pending.Offer.TargetMode,
                    GetProfile(pending.Offer)
                )
            );
            TargetSelectionChanged?.Invoke(pending.TargetRuntimeID);
        }

        private void RefreshPreview()
        {
            ActionTargetMode mode = pending.Offer.TargetMode;
            string details = mode switch
            {
                ActionTargetMode.SingleEnemy => pending.TargetRuntimeID == 0
                    ? "Choose an enemy"
                    : $"Enemy {pending.TargetRuntimeID} selected",
                ActionTargetMode.SingleAlly => pending.TargetRuntimeID == 0
                    ? "Choose an ally"
                    : $"Ally {pending.TargetRuntimeID} selected",
                ActionTargetMode.AllEnemies => "Targets all enemies",
                ActionTargetMode.Self => "Targets this character",
                _ => "No target required",
            };
            fieldSelectionPanel.SetDetails(GetLabel(pending.Offer), details);
            buttons.Clear();
            buttons.Add(new BattlePanelButton(BattlePanelAction.CancelTargeting, "Cancel"));
            buttons.Add(
                new BattlePanelButton(
                    BattlePanelAction.ConfirmTargeting,
                    "Confirm",
                    enabled: !RequiresPrimaryTarget(mode) || pending.TargetRuntimeID != 0
                )
            );
            fieldSelectionPanel.SetActions(buttons);
        }

        private bool TryReadPending(out EntityManager em, out ActionOrderSnapshot order)
        {
            order = null;
            if (!choosingTarget || pending.Offer == null)
            {
                em = default;
                return false;
            }
            BattleSelection selection = selectionController.CurrentSelection;
            return TryGetPlanningState(out BattlePresentationState battle, out em)
                && TryGetActionOrder(em, battle, out order)
                && PlanningInteractionRules.IsSamePlanningWindow(
                    pending.Window, PlanningInteractionRules.Window(battle, order))
                && pending.SourceRuntimeID == selection.RuntimeID
                && IsOwnFieldSource(selection, em, battle.ActiveSide)
                && TryRefreshPendingOffer(order);
        }

        public void ConfirmTargeting()
        {
            if (!choosingTarget)
                return;
            if (!TryReadPending(out EntityManager em, out ActionOrderSnapshot order))
            {
                CancelTargeting(false);
                selectionController.ClearSelection();
                return;
            }

            ActionTargetMode mode = pending.Offer.TargetMode;
            if (RequiresPrimaryTarget(mode) && !pending.Offer.AllowsTarget(pending.TargetRuntimeID))
            {
                pending.TargetRuntimeID = 0;
                RefreshPreview();
                TargetSelectionChanged?.Invoke(0);
                return;
            }
            Submit(pending.TargetRuntimeID);
        }

        private void OnCharacterClicked(CharacterPresenter clicked)
        {
            if (!choosingTarget || clicked == null)
                return;

            if (!TryReadPending(out EntityManager em, out ActionOrderSnapshot order))
            {
                CancelTargeting(false);
                selectionController.ClearSelection();
                return;
            }

            if (
                !RequiresPrimaryTarget(pending.Offer.TargetMode)
                || !pending.Offer.AllowsTarget(clicked.RuntimeID)
            )
                return;

            // Choosing a target changes preview state only. Confirm submits.
            pending.TargetRuntimeID = clicked.RuntimeID;
            RefreshPreview();
            TargetSelectionChanged?.Invoke(clicked.RuntimeID);
        }

        private void OnBackgroundClicked()
        {
            if (choosingTarget)
                CancelTargeting(true);
        }

        /// <summary>Also callable by a dedicated Cancel button or camera interaction UI.</summary>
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
                if (selection.IsNone)
                    return;
                fieldSelectionPanel.Show(selection);
                ConfigureActions(selection, em, battle, order);
            }
        }

        private void Submit(uint targetRuntimeID)
        {
            if (pending.Offer == null)
                return;

            if (!TryGetGateway(pending.Window.State.BattleRuntimeID, out BattleInputGateway gateway))
                return;

            gateway.RequestQueueAction(
                pending.Window.State.BattleRuntimeID,
                pending.Window.State.ActiveSide,
                pending.SourceRuntimeID,
                targetRuntimeID,
                pending.Offer.ActionType,
                pending.Offer.DefinitionID
            );

            // The input gateway queues a command; the simulation still decides
            // whether it is legal. Never deduct AP or mutate the queue here.
            CancelTargeting(false);
            pending = default;
            selectionController.ClearSelection();
        }

        private bool TryRefreshPendingOffer(ActionOrderSnapshot order)
        {
            if (pending.Offer == null)
                return false;
            foreach (PlanningActionOffer offer in order.Offers)
            {
                if (
                    offer.SourceRuntimeID != pending.SourceRuntimeID
                    || offer.DefinitionID != pending.Offer.DefinitionID
                    || offer.ActionType != pending.Offer.ActionType
                    || offer.TargetMode != pending.Offer.TargetMode
                )
                    continue;
                if (!offer.Enabled)
                    return false;
                pending.Offer = offer;
                return true;
            }
            return false;
        }

        private static CharacterActionDefinition FindPresentation(PlanningActionOffer offer)
        {
            WorldContext context = RunBootstrap.RootContext;
            if (
                context != null
                && context.TryResolve<ActionPresentationLibrary>(out var library)
                && library.TryGet(offer.DefinitionID, out var definition)
            )
                return definition;
            return null;
        }

        private static string GetLabel(PlanningActionOffer offer)
        {
            var definition = FindPresentation(offer);
            if (definition != null && !string.IsNullOrWhiteSpace(definition.DisplayName))
                return definition.DisplayName;
            return offer.ActionType switch
            {
                CharacterActionType.NormalAttack => "Normal Attack",
                CharacterActionType.SuperchargedAttack => "Supercharged Attack",
                CharacterActionType.FinalTrumpSkill => "Final Trump Skill",
                _ => offer.ActionType.ToString(),
            };
        }

        private static string GetProfile(PlanningActionOffer offer) =>
            FindPresentation(offer)?.PresentationProfile ?? "Attack";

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
            return order != null && order.BattleID == battle.BattleRuntimeID
                && order.ActiveContextID != 0 && order.Failure == SchedulerFailure.None;
        }

        private bool TryGetPlanningState(out BattlePresentationState battle, out EntityManager em)
        {
            if (!BattleInteractionMirror.TryRead(launchCoordinator, out battle, out em))
                return false;
            return battle.Phase == BattlePhase.Planning;
        }

        private static bool IsOwnFieldSource(
            BattleSelection selection, EntityManager em, BattleSide side)
        {
            return BattleInteractionMirror.TryGetCard(em, selection.RuntimeID, out var card)
                && PlanningInteractionRules.CanPlanSource(selection, card, side);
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
