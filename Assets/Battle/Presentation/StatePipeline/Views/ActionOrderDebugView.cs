using System;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Presentation
{
    /// <summary>
    /// Development interface over the authoritative action order mirror.
    ///
    /// Actor and target selection automatically follow the executing
    /// action or the next pending action in the active context.
    ///
    /// Developers may explicitly override either selection.
    /// All gameplay commands are submitted through the input gateway.
    /// </summary>
    public sealed class ActionOrderDebugView : MonoBehaviour
    {
        // Null means follow the authoritative action order.
        // Zero means explicitly select no entity.
        private uint? actorOverride;
        private uint? targetOverride;

        private ulong previousBattleID;
        private uint previousContextID;
        private BattleSide previousSide;
        private bool selectionScopeInitialised;

        private bool show = true;
        private bool controls;
        private bool simpleHistory = true;

        private Vector2 scroll;

        private void OnGUI()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD

            if (
                GUI.Button(
                    new Rect(460, 10, 210, 25),
                    show ? "Hide action order" : "Show action order"
                )
            )
                show = !show;

            if (
                !show
                || RunBootstrap.RootContext == null
                || !RunBootstrap.RootContext.TryResolve<BattlePresentationWorld>(
                    out var presentation
                )
                || !RunBootstrap.RootContext.TryResolve<BattleInputGateway>(out var gateway)
                || !presentation.EcsWorld.IsCreated
            )
                return;

            var em = presentation.EcsWorld.EntityManager;

            using var mirrorQuery = em.CreateEntityQuery(
                ComponentType.ReadOnly<ActionOrderMirror>()
            );

            using var battleQuery = em.CreateEntityQuery(
                ComponentType.ReadOnly<BattlePresentationState>()
            );

            if (mirrorQuery.IsEmptyIgnoreFilter || battleQuery.IsEmptyIgnoreFilter)
                return;

            var mirror = em.GetComponentObject<ActionOrderMirror>(mirrorQuery.GetSingletonEntity());

            var order = mirror.State;

            if (order == null)
                return;

            var battle = em.GetComponentData<BattlePresentationState>(
                battleQuery.GetSingletonEntity()
            );

            if (battle.BattleRuntimeID != order.BattleID)
                return;

            UpdateSelectionScope(order, battle);
            ValidateOverrides(order);

            ResolveAutomaticSelection(order, out uint automaticActor, out uint automaticTarget);

            GUILayout.BeginArea(
                new Rect(
                    460,
                    40,
                    Math.Max(240, Math.Min(650, Screen.width - 470)),
                    Math.Max(150, Screen.height - 50)
                ),
                GUI.skin.box
            );

            scroll = GUILayout.BeginScrollView(scroll);

            GUILayout.Label(
                $"ACTION ORDER | Battle {order.BattleID} | "
                    + $"{battle.Phase} | turn {battle.TurnNumber} | "
                    + $"epoch {order.PhaseEpoch}"
            );

            if (order.Failure != SchedulerFailure.None)
                GUILayout.Label($"Scheduler halted: {order.Failure}");

            if (order.HasExecuting)
                GUILayout.Label("Executing " + Describe(order.Executing));

            // =========================================================
            // ACTION QUEUE
            // =========================================================

            DrawActionQueue(order, battle, gateway);

            if (order.Selections.Length > 0)
            {
                GUILayout.Label(
                    "Enemy action selection pending: "
                        + "select a queue row above before Attacking can begin."
                );
            }

            GUILayout.Space(8);

            // =========================================================
            // ACTOR AND TARGET SELECTION
            // =========================================================

            DrawSelectionControls(order);

            uint actor = actorOverride ?? automaticActor;
            uint target = targetOverride ?? automaticTarget;

            GUILayout.Label(
                $"Selected actor: {DescribeSelection(actor)} "
                    + $"({DescribeSelectionMode(actorOverride)})"
            );

            GUILayout.Label(
                $"Selected target: {DescribeSelection(target)} "
                    + $"({DescribeSelectionMode(targetOverride)})"
            );

            GUILayout.Space(8);

            // =========================================================
            // MANUAL ACTION PLANNING
            // =========================================================

            if (battle.Phase == BattlePhase.Planning)
            {
                DrawPlanningControls(order, battle, gateway, actor, target);
            }

            // =========================================================
            // DEVELOPMENT CONTROLS
            // =========================================================

            if (
                GUILayout.Button(
                    controls ? "Hide development controls" : "Enable development controls"
                )
            )
            {
                controls = !controls;

                if (controls)
                    gateway.EnableSchedulerDebug(order.BattleID, battle.ActiveSide);
            }

            if (controls)
            {
                DrawDevelopmentControls(order, battle, gateway, actor, target);
            }

            // =========================================================
            // ARMED CONTROLS
            // =========================================================

            GUILayout.Space(8);

            GUILayout.Label($"Armed controls ({order.ArmedControls.Length}):");

            if (order.ArmedControls.Length == 0)
                GUILayout.Label("  None");

            foreach (var armed in order.ArmedControls)
            {
                GUILayout.Label(
                    $"  NEXT ATTEMPT | {armed.Kind} | "
                        + $"actor {armed.ActorRuntimeID}, "
                        + $"target {armed.TargetRuntimeID} | "
                        + $"context {armed.ContextID}"
                );
            }

            // =========================================================
            // EXECUTION HISTORY
            // =========================================================

            GUILayout.Space(8);

            GUILayout.Label(
                simpleHistory
                    ? "Execution history (simple):"
                    : "Scheduler transitions (detailed, latest 64):"
            );

            if (
                GUILayout.Button(
                    simpleHistory ? "Show detailed transitions" : "Show simple execution history"
                )
            )
            {
                simpleHistory = !simpleHistory;
            }

            foreach (var fact in mirror.Transitions)
            {
                string line = simpleHistory ? SimplifyTransition(fact) : DescribeTransition(fact);

                if (!string.IsNullOrEmpty(line))
                    GUILayout.Label(line);
            }

            GUILayout.EndScrollView();
            GUILayout.EndArea();

#endif
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD

        // =============================================================
        // SELECTION RESOLUTION
        // =============================================================

        /// <summary>
        /// Manual overrides belong to a particular battle,
        /// active player and execution context.
        ///
        /// Changing any of these restores automatic selection.
        /// </summary>
        private void UpdateSelectionScope(ActionOrderSnapshot order, BattlePresentationState battle)
        {
            bool changed =
                !selectionScopeInitialised
                || previousBattleID != order.BattleID
                || previousContextID != order.ActiveContextID
                || previousSide != battle.ActiveSide;

            if (!changed)
                return;

            ClearOverrides();

            previousBattleID = order.BattleID;
            previousContextID = order.ActiveContextID;
            previousSide = battle.ActiveSide;

            selectionScopeInitialised = true;
        }

        /// <summary>
        /// Discard manual selections that no longer exist
        /// in the current authoritative action order.
        /// </summary>
        private void ValidateOverrides(ActionOrderSnapshot order)
        {
            if (
                actorOverride.HasValue
                && actorOverride.Value != 0
                && !Contains(order.Actors, actorOverride.Value)
            )
            {
                actorOverride = null;
            }

            if (
                targetOverride.HasValue
                && targetOverride.Value != 0
                && !IsAvailableTarget(order, targetOverride.Value)
            )
            {
                targetOverride = null;
            }
        }

        /// <summary>
        /// Resolve the current selection from simulation-published data.
        ///
        /// Priority:
        /// 1. Executing action in the active context.
        /// 2. First pending action in the active context.
        /// 3. No selection.
        /// </summary>
        private static void ResolveAutomaticSelection(
            ActionOrderSnapshot order,
            out uint actor,
            out uint target
        )
        {
            actor = 0;
            target = 0;

            if (order.ActiveContextID == 0)
                return;

            if (order.HasExecuting && order.Executing.ContextID == order.ActiveContextID)
            {
                actor = order.Executing.SourceRuntimeID;
                target = order.Executing.TargetRuntimeID;
                return;
            }

            foreach (var context in order.Contexts)
            {
                if (context.ContextID != order.ActiveContextID)
                    continue;

                if (context.Pending.Length == 0)
                    return;

                var next = context.Pending[0];

                actor = next.SourceRuntimeID;
                target = next.TargetRuntimeID;

                return;
            }
        }

        private void ClearOverrides()
        {
            actorOverride = null;
            targetOverride = null;
        }

        private static bool Contains(uint[] values, uint value)
        {
            if (values == null || value == 0)
                return false;

            return Array.IndexOf(values, value) >= 0;
        }

        private static bool IsAvailableTarget(ActionOrderSnapshot order, uint runtimeID)
        {
            // Both friendly and opposing characters may be targets,
            // depending on the selected action.
            return Contains(order.Actors, runtimeID) || Contains(order.Targets, runtimeID);
        }

        private static string DescribeSelection(uint runtimeID)
        {
            return runtimeID == 0 ? "None" : runtimeID.ToString();
        }

        private static string DescribeSelectionMode(uint? selection)
        {
            return selection.HasValue ? "Manual override" : "Automatic";
        }

        // =============================================================
        // SELECTION UI
        // =============================================================

        private void DrawSelectionControls(ActionOrderSnapshot order)
        {
            GUILayout.Label("Actor and target selection");

            GUILayout.Label(
                "Selections follow the current action order unless "
                    + "explicitly overridden below."
            );

            if (GUILayout.Button("Resume automatic selection"))
                ClearOverrides();

            // Actor selection

            GUILayout.Label("Actor override:");

            GUILayout.BeginHorizontal();

            if (GUILayout.Button("Auto"))
                actorOverride = null;

            foreach (uint id in order.Actors)
            {
                string label = actorOverride == id ? $"Actor {id} [Selected]" : $"Actor {id}";

                if (GUILayout.Button(label))
                    actorOverride = id;
            }

            GUILayout.EndHorizontal();

            // Target selection

            GUILayout.Label("Target override:");

            GUILayout.BeginHorizontal();

            if (GUILayout.Button("Auto"))
                targetOverride = null;

            if (GUILayout.Button("No target"))
                targetOverride = 0;

            GUILayout.EndHorizontal();

            // Opposing characters

            GUILayout.BeginHorizontal();

            foreach (uint id in order.Targets)
            {
                string label = targetOverride == id ? $"Enemy {id} [Selected]" : $"Enemy {id}";

                if (GUILayout.Button(label))
                    targetOverride = id;
            }

            GUILayout.EndHorizontal();

            // Allied characters, including self

            GUILayout.BeginHorizontal();

            foreach (uint id in order.Actors)
            {
                string label = targetOverride == id ? $"Ally {id} [Selected]" : $"Ally {id}";

                if (GUILayout.Button(label))
                    targetOverride = id;
            }

            GUILayout.EndHorizontal();
        }

        // =============================================================
        // ACTION QUEUE UI
        // =============================================================

        private static void DrawActionQueue(
            ActionOrderSnapshot order,
            BattlePresentationState battle,
            BattleInputGateway gateway
        )
        {
            foreach (var context in order.Contexts)
            {
                GUILayout.Label(
                    $"Context {context.ContextID} "
                        + $"→ parent {context.ParentID}: "
                        + $"{context.Type}, {context.Status}, "
                        + $"AP {context.RemainingAP}, "
                        + $"actor restriction {context.RestrictedActor}"
                );

                for (int i = 0; i < context.Pending.Length; i++)
                {
                    var item = context.Pending[i];

                    GUILayout.Label($"  [{i}] {Describe(item)}");

                    GUILayout.BeginHorizontal();

                    bool editable =
                        battle.Phase == BattlePhase.Planning
                        && context.ContextID == order.ActiveContextID;

                    if (editable)
                    {
                        if (item.Origin == ActionOrigin.PlayerPlanned)
                        {
                            if (GUILayout.Button("Remove"))
                            {
                                gateway.RequestRemoveAction(
                                    order.BattleID,
                                    battle.ActiveSide,
                                    item.QueueActionID
                                );
                            }

                            if (i > 0 && GUILayout.Button("Move up"))
                            {
                                gateway.RequestMoveAction(
                                    order.BattleID,
                                    battle.ActiveSide,
                                    item.QueueActionID,
                                    i - 1
                                );
                            }

                            if (i + 1 < context.Pending.Length && GUILayout.Button("Move down"))
                            {
                                gateway.RequestMoveAction(
                                    order.BattleID,
                                    battle.ActiveSide,
                                    item.QueueActionID,
                                    i + 1
                                );
                            }
                        }

                        foreach (var offer in order.Selections)
                        {
                            if (
                                offer.ContextID == context.ContextID
                                && GUILayout.Button(
                                    $"{offer.Side}: interrupt " + $"#{item.QueueActionID}"
                                )
                            )
                            {
                                gateway.RequestSelectInterrupt(
                                    order.BattleID,
                                    offer.Side,
                                    offer.SelectionID,
                                    item.QueueActionID
                                );
                            }
                        }
                    }

                    GUILayout.EndHorizontal();
                }
            }
        }

        // =============================================================
        // MANUAL PLANNING UI
        // =============================================================

        private static void DrawPlanningControls(
            ActionOrderSnapshot order,
            BattlePresentationState battle,
            BattleInputGateway gateway,
            uint actor,
            uint target
        )
        {
            foreach (var offer in order.Offers)
            {
                if (offer.SourceRuntimeID != actor)
                    continue;

                bool oldEnabled = GUI.enabled;

                GUI.enabled =
                    oldEnabled
                    && offer.Enabled
                    && (!offer.RequiresPrimaryTarget || offer.AllowsTarget(target));

                if (GUILayout.Button($"Plan {offer.ActionType} " + $"(#{offer.DefinitionID})"))
                {
                    uint primaryTarget =
                        offer.RequiresPrimaryTarget ? target
                        : offer.TargetMode == ActionTargetMode.Self ? actor
                        : 0;

                    gateway.RequestQueueAction(
                        order.BattleID,
                        battle.ActiveSide,
                        actor,
                        primaryTarget,
                        offer.ActionType,
                        offer.DefinitionID
                    );
                }

                GUI.enabled = oldEnabled;
            }

            if (GUILayout.Button("Commit Planning"))
            {
                gateway.RequestEndPlanning(order.BattleID, battle.ActiveSide);
            }

            if (GUILayout.Button("Revert this Planning window"))
            {
                gateway.RequestRevertStage(order.BattleID, battle.ActiveSide);
            }
        }

        // =============================================================
        // DEVELOPMENT OPERATIONS
        // =============================================================

        private static void DrawDevelopmentControls(
            ActionOrderSnapshot order,
            BattlePresentationState battle,
            BattleInputGateway gateway,
            uint actor,
            uint target
        )
        {
            GUILayout.Label(
                "Development requests are validated by simulation. "
                    + "Armed requests run at the next action attempt."
            );

            if (actor == 0)
            {
                GUILayout.Label(
                    "No actor available. Queue an action in-game " + "or select an actor manually."
                );
            }

            DebugButton(
                "Insert next automatically",
                ActionControlKind.InsertNext,
                order,
                battle,
                gateway,
                actor,
                target
            );

            DebugButton(
                "Append automatically",
                ActionControlKind.Append,
                order,
                battle,
                gateway,
                actor,
                target
            );

            DebugButton(
                "Arm next attempt: interrupt",
                ActionControlKind.InterruptCurrent,
                order,
                battle,
                gateway,
                actor,
                target
            );

            DebugButton(
                "Arm next attempt: replace with selected actor",
                ActionControlKind.ReplaceCurrent,
                order,
                battle,
                gateway,
                actor,
                target
            );

            DebugButton(
                "Arm Extra Action after next action",
                ActionControlKind.ExtraAction,
                order,
                battle,
                gateway,
                actor,
                target
            );

            DebugButton(
                "Arm Extra Turn after next action",
                ActionControlKind.ExtraTurn,
                order,
                battle,
                gateway,
                actor,
                target
            );

            DebugButton(
                "Skip selected target owner's next normal turn",
                ActionControlKind.SkipTurn,
                order,
                battle,
                gateway,
                actor,
                target,
                requiresTarget: true
            );

            DebugButton(
                "Offer enemy preselected interruption",
                ActionControlKind.OfferInterruptSelection,
                order,
                battle,
                gateway,
                actor,
                target,
                requiresTarget: true,
                requiresEnemy: true
            );
        }

        /// <summary>
        /// All developer operations consume the same resolved selection.
        ///
        /// The UI performs basic availability checks.
        /// Simulation remains responsible for gameplay validation.
        /// </summary>
        private static void DebugButton(
            string label,
            ActionControlKind kind,
            ActionOrderSnapshot order,
            BattlePresentationState battle,
            BattleInputGateway gateway,
            uint actor,
            uint target,
            bool requiresTarget = false,
            bool requiresEnemy = false
        )
        {
            bool oldEnabled = GUI.enabled;

            bool validActor = actor != 0 && Contains(order.Actors, actor);

            bool validTarget = !requiresTarget || IsAvailableTarget(order, target);

            bool validEnemy = !requiresEnemy || Contains(order.Targets, target);

            GUI.enabled =
                oldEnabled
                && order.Failure == SchedulerFailure.None
                && validActor
                && validTarget
                && validEnemy;

            if (GUILayout.Button(label))
            {
                // Debug authority belongs to the individual player.
                // Refresh it before submitting a developer command.
                gateway.EnableSchedulerDebug(order.BattleID, battle.ActiveSide);

                gateway.RequestDebugSchedulerControl(
                    order.BattleID,
                    battle.ActiveSide,
                    kind,
                    actor,
                    target
                );
            }

            GUI.enabled = oldEnabled;
        }

        // =============================================================
        // EXECUTION HISTORY
        // =============================================================

        private static string SimplifyTransition(SchedulerFactPayload fact)
        {
            switch (fact.Kind)
            {
                case SchedulerFactKind.Enqueued:
                    return $"Queued: actor {fact.SourceRuntimeID} - "
                        + $"{fact.ActionType} (#{fact.QueueActionID})";

                case SchedulerFactKind.Inserted:
                    return fact.Origin == ActionOrigin.InterruptReplacement
                        ? $"Replacement inserted: actor "
                            + $"{fact.SourceRuntimeID} - {fact.ActionType} "
                            + $"(#{fact.QueueActionID}, "
                            + $"caused by execution {fact.CausingExecutionID})"
                        : $"Inserted: actor {fact.SourceRuntimeID} - "
                            + $"{fact.ActionType} (#{fact.QueueActionID})";

                case SchedulerFactKind.Interrupted:
                    return $"INTERRUPTED: actor {fact.SourceRuntimeID} "
                        + $"(execution {fact.ExecutionID})";

                case SchedulerFactKind.Cancelled:
                    return $"CANCELLED: actor {fact.SourceRuntimeID} "
                        + $"(action #{fact.QueueActionID})";

                case SchedulerFactKind.Completed:
                    return $"Completed: actor {fact.SourceRuntimeID} - "
                        + $"{fact.ActionType} "
                        + $"(execution {fact.ExecutionID})";

                case SchedulerFactKind.Failed:
                    return $"FAILED: actor {fact.SourceRuntimeID} "
                        + $"(execution {fact.ExecutionID})";

                case SchedulerFactKind.ContextSuspended:
                    return $"  Paused context {fact.ContextID}";

                case SchedulerFactKind.ContextActivated:
                    return fact.ContextType == AttackingStageExecutionType.NormalTurn
                        ? $"Normal turn started (context {fact.ContextID})"
                        : $"{fact.ContextType} started "
                            + $"(context {fact.ContextID}, "
                            + $"parent {fact.ParentContextID})";

                case SchedulerFactKind.ContextResumed:
                    return $"  Resumed context {fact.ContextID}";

                case SchedulerFactKind.ContextCompleted:
                    return $"Context {fact.ContextID} finished " + $"({fact.ContextType})";

                case SchedulerFactKind.Removed:
                    return $"Removed pending action #{fact.QueueActionID}";

                case SchedulerFactKind.Moved:
                    return $"Reordered action #{fact.QueueActionID}";

                case SchedulerFactKind.StageSkipped:
                    return $"Stage skipped in context {fact.ContextID}";

                default:
                    return null;
            }
        }

        private static string DescribeTransition(SchedulerFactPayload fact) =>
            $"{fact.Kind}: context {fact.ContextID}, "
            + $"queue {fact.QueueActionID}, "
            + $"execution {fact.ExecutionID}, "
            + $"source {fact.SourceRuntimeID}, "
            + $"cause {fact.CausingExecutionID}, "
            + $"{fact.Outcome}";
#endif

        public static string Describe(ActionOrderItem item) =>
            $"#{item.QueueActionID} / exec {item.ExecutionID}: "
            + $"actor {item.SourceRuntimeID}, {item.ActionType}, "
            + $"target {item.TargetMode}:{item.TargetRuntimeID}, "
            + $"{item.Origin}, {item.Outcome}, "
            + $"cause {item.CausingExecutionID}";
    }
}
