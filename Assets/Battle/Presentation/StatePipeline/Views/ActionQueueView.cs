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
    // Renders the visible context tree; only authoritative planning rows may submit edits.
    public sealed class ActionQueueView : MonoBehaviour
    {
        [SerializeField] private BattleLaunchCoordinator launchCoordinator;
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private RectTransform rowsRoot;
        [SerializeField] private ActionQueueRowView rowPrefab;
        [SerializeField] private TMP_Text emptyText;

        // Action and request identities are from independent counters. Keep their key spaces separate.
        private readonly Dictionary<(byte kind, ulong id), ActionQueueRowView> activeRows = new();
        private readonly Stack<ActionQueueRowView> pool = new();
        private readonly HashSet<(byte kind, ulong id)> used = new();
        private readonly List<(byte kind, ulong id)> retired = new();
        private ActionOrderSnapshot renderedOrder;
        private ulong renderedBattleID, renderedRevision;
        private uint renderedEpoch, renderedContextID;
        private bool renderedEditable, dirty = true;
        private BattleVisibleState renderedPlanningWindow;
        private int renderedCount;

        private void OnEnable()
        {
            if (launchCoordinator == null || panelRoot == null || rowsRoot == null || rowPrefab == null)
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
            foreach (var row in activeRows.Values) Unsubscribe(row);
            foreach (var row in pool) Unsubscribe(row);
        }
        private void Unsubscribe(ActionQueueRowView row)
        {
            if (row == null) return;
            row.RemoveRequested -= OnRemoveRequested;
            row.MoveRequested -= OnMoveRequested;
        }

        private bool TryReadVisible(out BattleVisibleState state, out ActionOrderMirror mirror)
        {
            state = default;
            mirror = null;
            var root = RunBootstrap.RootContext;
            if (root == null || !root.TryResolve<BattlePresentationWorld>(out var presentation)) return false;
            var world = presentation.EcsWorld;
            if (world == null || !world.IsCreated) return false;
            var em = world.EntityManager;
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<BattlePresentationState>(), ComponentType.ReadOnly<BattleVisibleState>());
            using var orderQuery = em.CreateEntityQuery(ComponentType.ReadOnly<ActionOrderMirror>());
            if (query.CalculateEntityCount() != 1 || orderQuery.CalculateEntityCount() != 1) return false;
            var entity = query.GetSingletonEntity();
            state = em.GetComponentData<BattleVisibleState>(entity);
            if (state.State.BattleRuntimeID != em.GetComponentData<BattlePresentationState>(entity).BattleRuntimeID) return false;
            mirror = em.GetComponentObject<ActionOrderMirror>(orderQuery.GetSingletonEntity());
            return true;
        }

        private void Update()
        {
            if (!TryReadVisible(out var battle, out var mirror)) { Hide(); return; }
            ulong battleID = battle.State.BattleRuntimeID;
            if (renderedBattleID != battleID) Hide();
            var visible = mirror.Visible;
            var active = visible.ActiveContext;
            bool hasHistory = visible.BattleID == battleID && active != null && active.ContextID == battle.ActiveContextID;
            bool planning = battle.State.Phase == BattlePhase.Planning;
            bool attacking = battle.State.Phase == BattlePhase.Attacking;
            bool childDrawing = battle.State.Phase == BattlePhase.Drawing && hasHistory && active.ParentContextID != 0;

            if (!planning && !attacking && !childDrawing) { Hide(); return; }

            // During planning we still use the authoritative snapshot for the active editable queue.
            // During playback we deliberately do NOT use BattleInteractionMirror as a render gate.
            ActionOrderSnapshot order = null;
            ActionOrderContextView planningContext = null;
            BattleVisibleState planningWindow = default;
            bool planningReady = planning && TryReadPlanning(out order, out planningContext, out planningWindow);
            bool canEdit = planningReady && order.Failure == SchedulerFailure.None;
            if (planning && !planningReady)
            {
                // A commit may have advanced simulation but not the visible phase. Preserve the rows.
                Freeze();
                return;
            }
            if (planningReady && planningContext.ParentID != 0 && !hasHistory)
            {
                // Recovery must reconstruct the suspended hierarchy before revealing child rows.
                Freeze();
                return;
            }
            if (attacking && (!hasHistory || !active.HasQueueSeed)) { Freeze(); return; }

            if (!dirty && renderedBattleID == battleID && renderedRevision == visible.Revision &&
                renderedEpoch == battle.PhaseEpoch && renderedContextID == battle.ActiveContextID &&
                renderedEditable == canEdit && ReferenceEquals(renderedOrder, order) &&
                (!planningReady || PlanningInteractionRules.IsSamePlanningWindow(renderedPlanningWindow, planningWindow))) return;

            used.Clear();
            renderedCount = 0;
            if (hasHistory)
            {
                var root = active;
                while (root.ParentContextID != 0 && visible.Contexts.TryGetValue(root.ParentContextID, out var parent)) root = parent;
                RenderContext(visible, root, planningContext, canEdit, 0);
            }
            else if (planningReady)
                RenderPlanning(planningContext, canEdit, 0);

            ReleaseUnused();
            if (emptyText != null)
            {
                emptyText.text = "No actions queued";
                emptyText.gameObject.SetActive(renderedCount == 0);
            }
            renderedBattleID = battleID;
            renderedRevision = visible.Revision;
            renderedEpoch = battle.PhaseEpoch;
            renderedContextID = battle.ActiveContextID;
            renderedEditable = canEdit;
            renderedOrder = order;
            renderedPlanningWindow = planningWindow;
            dirty = false;
            panelRoot.SetActive(true);
        }

        private void RenderContext(VisibleActionOrder visible, VisibleActionContext context,
            ActionOrderContextView planning, bool canEdit, int depth)
        {
            if (context.Executing.HasValue)
            {
                var item = context.Executing.Value;
                string status = item.Outcome == ActionOutcome.Interrupted ? "Interrupted" :
                    item.Outcome == ActionOutcome.Cancelled ? "Cancelled" : "Executing";
                RenderAction(item, 0, 1, false, status, depth);
            }

            uint renderedChild = 0;
            foreach (var request in context.PendingChildren)
            {
                string type = request.Type == AttackingStageExecutionType.ExtraAction ? "Extra action" : "Extra turn";
                string status = request.HasActivated ? "Active" : "Upcoming";
                Row((1, request.RequestID)).BindContext($"[{status}] #{request.RecipientRuntimeID} — {type}", depth);
                if (request.HasActivated && visible.Contexts.TryGetValue(request.ChildContextID, out var child))
                {
                    renderedChild = child.ContextID;
                    RenderContext(visible, child, planning, canEdit, depth + 1);
                }
            }
            // Direct child creation is supported by tests and development helpers without a request ID.
            foreach (var child in visible.Contexts.Values)
                if (child.ParentContextID == context.ContextID && child.ContextID != renderedChild && child.Status != AttackingStageExecutionStatus.Completed)
                {
                    Row((2, child.ContextID)).BindContext($"[Active] #{child.ActingCharacterRuntimeID} — {child.Type}", depth);
                    RenderContext(visible, child, planning, canEdit, depth + 1);
                }

            if (planning != null && planning.ContextID == context.ContextID)
            {
                RenderPlanning(planning, canEdit, depth);
                return;
            }
            bool suspended = context.Status == AttackingStageExecutionStatus.Suspended;
            for (int i = 0; i < context.Pending.Count; i++)
                RenderAction(context.Pending[i], i, context.Pending.Count, false, suspended ? "Suspended" : null, depth);
        }

        private void RenderPlanning(ActionOrderContextView context, bool canEdit, int depth)
        {
            for (int i = 0; i < context.Pending.Length; i++)
            {
                var item = context.Pending[i];
                RenderAction(item, i, context.Pending.Length, canEdit && item.Origin == ActionOrigin.PlayerPlanned, null, depth);
            }
        }
        private void RenderAction(ActionOrderItem item, int index, int count, bool editable, string status, int depth)
        {
            Row((0, item.QueueActionID)).Bind(item, index, count, editable, status, depth);
        }
        private ActionQueueRowView Row((byte kind, ulong id) key)
        {
            if (!activeRows.TryGetValue(key, out var row))
            {
                if (pool.Count != 0) row = pool.Pop();
                else
                {
                    row = Instantiate(rowPrefab, rowsRoot);
                    row.RemoveRequested += OnRemoveRequested;
                    row.MoveRequested += OnMoveRequested;
                }
                activeRows.Add(key, row);
            }
            used.Add(key);
            row.transform.SetSiblingIndex(renderedCount++);
            row.gameObject.SetActive(true);
            return row;
        }
        private void ReleaseUnused()
        {
            retired.Clear();
            foreach (var pair in activeRows)
                if (!used.Contains(pair.Key)) retired.Add(pair.Key);
            foreach (var key in retired)
            {
                var row = activeRows[key];
                row.DisableEditing();
                row.gameObject.SetActive(false);
                activeRows.Remove(key);
                pool.Push(row);
            }
        }
        private void Freeze()
        {
            foreach (var row in activeRows.Values) row.DisableEditing();
            renderedOrder = null;
            renderedPlanningWindow = default;
            dirty = true;
        }
        private void Hide()
        {
            Freeze();
            used.Clear();
            ReleaseUnused();
            renderedBattleID = 0;
            if (panelRoot != null) panelRoot.SetActive(false);
        }

        // The original authoritative edit checks are retained.
        private bool TryReadPlanning(out ActionOrderSnapshot order, out ActionOrderContextView context, out BattleVisibleState window)
        {
            order = null; context = null; window = default;
            if (!BattleInteractionMirror.TryRead(launchCoordinator, out BattlePresentationState battle, out EntityManager em)
                || battle.Phase != BattlePhase.Planning) return false;
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<ActionOrderMirror>());
            if (query.CalculateEntityCount() != 1) return false;
            order = em.GetComponentObject<ActionOrderMirror>(query.GetSingletonEntity()).State;
            if (order == null || order.BattleID != battle.BattleRuntimeID || order.ActiveContextID == 0) return false;
            foreach (var candidate in order.Contexts)
                if (candidate.ContextID == order.ActiveContextID && candidate.Status == AttackingStageExecutionStatus.Active)
                {
                    context = candidate;
                    window = PlanningInteractionRules.Window(battle, order);
                    return true;
                }
            return false;
        }
        private bool TryResolveEdit(uint queueID, out ActionOrderSnapshot order,
            out ActionOrderContextView context, out int index, out BattleSide side,
            out BattleInputGateway gateway)
        {
            index = -1; side = default; gateway = null;
            if (!TryReadPlanning(out order, out context, out var window)
                || !renderedEditable
                || !PlanningInteractionRules.IsSamePlanningWindow(renderedPlanningWindow, window)
                || !PlanningInteractionRules.TryResolveEditableIndex(order, renderedOrder, context, queueID, out index))
                return false;
            side = window.State.ActiveSide;
            var root = RunBootstrap.RootContext;
            return root != null && root.TryResolve(out gateway) && gateway.IsBattleInputAllowed(order.BattleID);
        }

        private void OnRemoveRequested(uint queueID)
        {
            if (TryResolveEdit(queueID, out var order, out _, out _, out var side, out var gateway))
                gateway.RequestRemoveAction(order.BattleID, side, queueID);
        }

        private void OnMoveRequested(uint queueID, int delta)
        {
            if (!TryResolveEdit(queueID, out var order, out var context, out int index, out var side, out var gateway)) return;
            int destination = index + delta;
            if (destination >= 0 && destination < context.Pending.Length)
                gateway.RequestMoveAction(order.BattleID, side, queueID, destination);
        }
    }
}
