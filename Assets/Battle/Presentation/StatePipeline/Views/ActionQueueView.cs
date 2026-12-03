using System.Collections.Generic;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using TMPro;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Presentation.Input
{
    /// <summary>Planning-stage queue UI backed exclusively by the presentation mirror.</summary>
    public sealed class ActionQueueView : MonoBehaviour
    {
        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [SerializeField]
        private BattleSide controlledSide = BattleSide.SideA;

        [SerializeField]
        private GameObject panelRoot;

        [SerializeField]
        private RectTransform rowsRoot;

        [SerializeField]
        private ActionQueueRowView rowPrefab;

        [SerializeField]
        private TMP_Text emptyText;

        private readonly List<ActionQueueRowView> rows = new();
        private ActionOrderSnapshot renderedOrder;

        private void OnEnable()
        {
            if (
                launchCoordinator == null
                || panelRoot == null
                || rowsRoot == null
                || rowPrefab == null
            )
            {
                Debug.LogError("[Action Queue] Missing references.", this);
                enabled = false;
                return;
            }
            Hide();
        }

        private void OnDisable() => Hide();

        private void OnDestroy()
        {
            foreach (ActionQueueRowView row in rows)
            {
                if (row == null)
                    continue;
                row.RemoveRequested -= OnRemoveRequested;
                row.MoveRequested -= OnMoveRequested;
            }
        }

        private void Update()
        {
            if (!TryReadActive(out ActionOrderSnapshot order, out ActionOrderContextView context))
            {
                Hide();
                return;
            }
            if (!ReferenceEquals(order, renderedOrder))
                Render(order, context);
        }

        private bool TryReadActive(
            out ActionOrderSnapshot order,
            out ActionOrderContextView context
        )
        {
            order = null;
            context = null;
            if (
                !BattleInteractionMirror.TryRead(
                    launchCoordinator,
                    out BattlePresentationState battle,
                    out EntityManager em
                )
                || battle.Phase != BattlePhase.Planning
                || battle.ActiveSide != controlledSide
            )
                return false;

            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<ActionOrderMirror>());
            if (query.CalculateEntityCount() != 1)
                return false;
            order = em.GetComponentObject<ActionOrderMirror>(query.GetSingletonEntity()).State;
            if (
                order == null
                || order.BattleID != battle.BattleRuntimeID
                || order.ActiveContextID == 0
            )
                return false;
            foreach (ActionOrderContextView candidate in order.Contexts)
            {
                if (
                    candidate.ContextID != order.ActiveContextID
                    || candidate.Status != AttackingStageExecutionStatus.Active
                )
                    continue;
                context = candidate;
                return true;
            }
            return false;
        }

        private void Render(ActionOrderSnapshot order, ActionOrderContextView context)
        {
            renderedOrder = order;
            int count = context.Pending.Length;
            EnsurePool(count);
            for (int i = 0; i < rows.Count; i++)
            {
                bool visible = i < count;
                if (visible)
                {
                    ActionOrderItem item = context.Pending[i];
                    rows[i]
                        .Bind(
                            item,
                            i,
                            count,
                            order.Failure == SchedulerFailure.None
                                && item.Origin == ActionOrigin.PlayerPlanned
                        );
                }
                rows[i].gameObject.SetActive(visible);
            }
            if (emptyText != null)
            {
                emptyText.text = "No actions queued";
                emptyText.gameObject.SetActive(count == 0);
            }
            panelRoot.SetActive(true);
        }

        private void EnsurePool(int count)
        {
            while (rows.Count < count)
            {
                ActionQueueRowView row = Instantiate(rowPrefab, rowsRoot);
                row.gameObject.SetActive(false);
                row.RemoveRequested += OnRemoveRequested;
                row.MoveRequested += OnMoveRequested;
                rows.Add(row);
            }
        }

        private void Hide()
        {
            renderedOrder = null;
            if (panelRoot != null)
                panelRoot.SetActive(false);
        }

        private bool TryResolveEdit(
            uint queueID,
            out ActionOrderSnapshot order,
            out ActionOrderContextView context,
            out int index,
            out BattleInputGateway gateway
        )
        {
            index = -1;
            gateway = null;
            if (!TryReadActive(out order, out context))
                return false;
            // Do not apply edits from a row rendered for an old snapshot/context.
            if (!ReferenceEquals(order, renderedOrder))
            {
                Render(order, context);
                return false;
            }
            if (order.Failure != SchedulerFailure.None)
                return false;
            for (int i = 0; i < context.Pending.Length; i++)
            {
                if (context.Pending[i].QueueActionID != queueID)
                    continue;
                if (context.Pending[i].Origin != ActionOrigin.PlayerPlanned)
                    return false;
                index = i;
                break;
            }
            if (index < 0)
                return false;
            WorldContext root = RunBootstrap.RootContext;
            return root != null
                && root.TryResolve(out gateway)
                && gateway.IsBattleInputAllowed(order.BattleID);
        }

        private void OnRemoveRequested(uint queueID)
        {
            if (
                !TryResolveEdit(
                    queueID,
                    out ActionOrderSnapshot order,
                    out _,
                    out _,
                    out BattleInputGateway gateway
                )
            )
                return;
            gateway.RequestRemoveAction(order.BattleID, controlledSide, queueID);
        }

        private void OnMoveRequested(uint queueID, int delta)
        {
            if (
                !TryResolveEdit(
                    queueID,
                    out ActionOrderSnapshot order,
                    out ActionOrderContextView context,
                    out int index,
                    out BattleInputGateway gateway
                )
            )
                return;
            int destination = index + delta;
            if (destination < 0 || destination >= context.Pending.Length)
                return;
            gateway.RequestMoveAction(order.BattleID, controlledSide, queueID, destination);
        }
    }
}
