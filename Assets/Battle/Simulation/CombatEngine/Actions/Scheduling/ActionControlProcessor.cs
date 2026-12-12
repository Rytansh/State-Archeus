using System;
using System.Collections.Generic;
using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Presentation.State;
using Unity.Entities;
using Archeus.Battle.Events.Context;

namespace Archeus.Battle.Scheduling
{
    /// <summary>Non-structural scheduler mutations; context creation is deferred to the phase controller.</summary>
    public static class ActionControlProcessor
    {
        private const int MaximumControlsPerTurn = 2048;

        public static bool Enqueue(
            EntityManager em,
            Entity battle,
            ActionControlRequest request,
            out ulong id
        )
        {
            id = 0;
            if (
                !ActionQueueService.Healthy(em, battle)
                || !em.HasBuffer<ActionControlRequest>(battle)
                || RequestValidity(em, battle, request) == ValidityState.Invalid
            )
                return false;
            var pending = em.GetBuffer<ActionControlRequest>(battle);
            if (pending.Length >= ActionQueueAlgorithms.MaximumControlsPerBoundary)
            {
                ActionQueueService.Fail(em, battle, SchedulerFailure.OperationLimit);
                return false;
            }
            if (!AssignIdentity(em, battle, ref request))
                return false;
            id = request.RequestID;
            pending.Add(request);
            return true;
        }

        private static bool AssignIdentity(EntityManager em, Entity battle, ref ActionControlRequest request)
        {
            var counter = em.GetComponentData<ActionSchedulerCounters>(battle);
            if (request.RequestID == 0)
            {
                if (counter.NextControlID == 0 || counter.NextControlID == ulong.MaxValue)
                {
                    ActionQueueService.Fail(em, battle, SchedulerFailure.IdentityExhausted);
                    return false;
                }
                request.RequestID = counter.NextControlID++;
                em.SetComponentData(battle, counter);
            }
            else if (request.RequestID >= counter.NextControlID)
                return false;
            return true;
        }

        // Only the event scheduler holds this boundary. Enqueuing a current-action control
        // through an ordinary behaviour or frame zero can never accept an interruption.
        internal static bool TryIntercept(EntityManager em, Entity battle, ActionControlRequest request)
        {
            if (!ActionQueueService.Healthy(em, battle) || request.RequestID != 0
                || !Archeus.Battle.VM.AbilityOpcodeSemantics.IsCurrentControl(request.Kind)
                || request.Validity.Key != CausalScope.Action(request.ExecutionID).Key
                || !CausalValidity.OwnBoundaryPending(em.GetBuffer<CausalScopeRecord>(battle), request.Validity)
                || CausalValidity.State(em, battle, request.Action.Validity) != ValidityState.Valid)
                return false;
            var state = em.GetComponentData<ActionSchedulerState>(battle);
            var counters = em.GetComponentData<ActionSchedulerCounters>(battle);
            if (state.ControlsThisTurn >= MaximumControlsPerTurn)
            {
                ActionQueueService.Fail(em, battle, SchedulerFailure.OperationLimit);
                return false;
            }
            if (counters.NextControlID == 0 || counters.NextControlID == ulong.MaxValue)
            {
                ActionQueueService.Fail(em, battle, SchedulerFailure.IdentityExhausted);
                return false;
            }
            // This synchronous path has no queued request. Allocate a control identity only
            // for a decision that commits. Apply can also advance the queue-action counter.
            if (!Apply(em, battle, request)) return false;
            AssignIdentity(em, battle, ref request);
            state.ControlsThisTurn++;
            em.SetComponentData(battle, state);
            em.GetBuffer<ActionControlResult>(battle).Add(new ActionControlResult
                { RequestID = request.RequestID, Accepted = true });
            return true;
        }

        public static void ApplyFrame(EntityManager em, Entity battle, uint frameID)
        {
            if (
                !ActionQueueService.Healthy(em, battle)
                || !em.HasBuffer<ActionControlRequest>(battle)
            )
                return;
            var requests = em.GetBuffer<ActionControlRequest>(battle);
            var eligible = new List<ActionControlRequest>();
            for (int i = requests.Length - 1; i >= 0; i--)
                if (requests[i].FrameID == frameID && RequestValidity(em, battle, requests[i]) != ValidityState.Waiting)
                {
                    eligible.Add(requests[i]);
                    requests.RemoveAt(i);
                }
            eligible.Sort(
                (a, b) =>
                    ActionQueueAlgorithms.CompareControl(
                        a.Priority,
                        a.OwnerRuntimeID,
                        a.RegistrationIndex,
                        a.TriggerIndex,
                        a.RequestID,
                        b.Priority,
                        b.OwnerRuntimeID,
                        b.RegistrationIndex,
                        b.TriggerIndex,
                        b.RequestID
                    )
            );
            int nextPosition = 0;
            foreach (var original in eligible)
            {
                var request = original;
                bool front =
                    request.Kind == ActionControlKind.InsertNext
                    || request.Kind == ActionControlKind.ReplaceCurrent;
                if (front)
                    request.Position = nextPosition;
                if (ApplyOnce(em, battle, request, true) && front)
                    nextPosition++;
            }
        }

        private static ValidityState RequestValidity(EntityManager em, Entity battle, ActionControlRequest request) =>
            CausalValidity.State(em, battle, request.RequiredScope);

        internal static void RejectActorRequests(EntityManager em, Entity battle, Entity actor)
        {
            uint ownerID = ActionOrderPublication.RuntimeID(em, actor);
            var requests = em.GetBuffer<ActionControlRequest>(battle);
            for (int i = requests.Length - 1; i >= 0; i--)
            {
                var request = requests[i];
                if (request.Action.Source != actor && (ownerID == 0 || request.OwnerRuntimeID != ownerID))
                    continue;
                requests.RemoveAt(i);
                ApplyOnce(em, battle, request, false);
            }
            var armed = em.GetBuffer<ArmedActionControl>(battle);
            for (int i = armed.Length - 1; i >= 0; i--)
            {
                var request = armed[i].Request;
                if (request.Action.Source != actor && (ownerID == 0 || request.OwnerRuntimeID != ownerID))
                    continue;
                armed.RemoveAt(i);
                ApplyOnce(em, battle, request, false);
            }
        }

        internal static void RejectInvalidRequests(EntityManager em, Entity battle)
        {
            if (!em.HasBuffer<ActionControlRequest>(battle)) return;
            var requests = em.GetBuffer<ActionControlRequest>(battle);
            for (int i = 0; i < requests.Length;)
            {
                var request = requests[i];
                if (RequestValidity(em, battle, request) != ValidityState.Invalid)
                {
                    i++;
                    continue;
                }
                requests.RemoveAt(i);
                ApplyOnce(em, battle, request, false);
            }
        }

        private static bool ApplyOnce(EntityManager em, Entity battle, ActionControlRequest request, bool permitted)
        {
            var state = em.GetComponentData<ActionSchedulerState>(battle);
            var results = em.GetBuffer<ActionControlResult>(battle);
            bool duplicate = request.RequestID <= state.RetiredControlID;
            foreach (var previous in results)
                if (previous.RequestID == request.RequestID)
                    duplicate = true;
            if (duplicate)
                return false;
            if (!permitted)
            {
                results.Add(new ActionControlResult { RequestID = request.RequestID, Accepted = false });
                return false;
            }
            if (++state.ControlsThisTurn > MaximumControlsPerTurn)
            {
                em.SetComponentData(battle, state);
                ActionQueueService.Fail(em, battle, SchedulerFailure.OperationLimit);
                return false;
            }
            em.SetComponentData(battle, state);
            bool accepted = RequestValidity(em, battle, request) == ValidityState.Valid
                && !Archeus.Battle.VM.AbilityOpcodeSemantics.IsCurrentControl(request.Kind)
                && Apply(em, battle, request);
            // No structural changes occur in Apply, so this buffer remains valid.
            results.Add(
                new ActionControlResult { RequestID = request.RequestID, Accepted = accepted }
            );
            return accepted;
        }

        private static bool Apply(EntityManager em, Entity battle, ActionControlRequest request)
        {
            if (
                !ActionQueueService.Healthy(em, battle)
                || !ActionQueueService.TryActive(em, battle, out Entity context, out var data)
                || data.ContextID != request.ContextID
            )
                return false;
            BattlePhase phase = em.GetComponentData<BattleState>(battle).Phase;
            if (
                phase != BattlePhase.Attacking
                && phase != BattlePhase.Planning
                && request.Kind != ActionControlKind.SkipTurn
                && request.Kind != ActionControlKind.SkipStages
            )
                return false;
            var pending = em.GetBuffer<PlannedAction>(context);
            var storage = new EcsActionQueue(pending);
            switch (request.Kind)
            {
                case ActionControlKind.InterruptCurrent:
                case ActionControlKind.CancelCurrent:
                case ActionControlKind.ReplaceCurrent:
                {
                    var states = em.GetBuffer<ActionExecutionState>(battle);
                    int index = -1;
                    for (int i = 0; i < states.Length; i++)
                        if (
                            states[i].ActionExecutionID == request.ExecutionID
                            && states[i].ContextID == data.ContextID
                        )
                            index = i;
                    if (index < 0 || !ActionQueueAlgorithms.CanInterrupt(states[index].Outcome))
                        return false;
                    var current = states[index];
                    var attempted = current.Action;
                    if (!ActionQueueService.PrepareAttempt(em, battle, data, ref attempted,
                        attempted.Origin == ActionOrigin.PlayerPlanned, out _))
                        return false;
                    PlannedAction replacement = request.Action;
                    uint inserted = 0;
                    int closestPosition = Math.Min(request.Position, pending.Length);
                    if (request.Kind == ActionControlKind.ReplaceCurrent)
                    {
                        replacement.Origin = ActionOrigin.InterruptReplacement;
                        replacement.CausingExecutionID = current.ActionExecutionID;
                        replacement.InheritedSource = current.Source;
                        replacement.ReservedAP = 0;
                        if (
                            !ActionQueueService.Validate(
                                em,
                                battle,
                                data,
                                ref replacement,
                                false,
                                out _
                            )
                            || !ActionQueueService.TryInsert(
                                em,
                                battle,
                                context,
                                replacement,
                                closestPosition,
                                SchedulerFactKind.Inserted,
                                out inserted,
                                false
                            )
                        )
                            return false;
                    }
                    current.Outcome =
                        request.Kind == ActionControlKind.CancelCurrent
                            ? ActionOutcome.Cancelled
                            : ActionOutcome.Interrupted;
                    states[index] = current;
                    ActionOrderPublication.Emit(
                        em,
                        battle,
                        current.Outcome == ActionOutcome.Interrupted
                            ? SchedulerFactKind.Interrupted
                            : SchedulerFactKind.Cancelled,
                        current.Action,
                        current.Outcome,
                        current.ActionExecutionID
                    );
                    if (inserted != 0)
                    {
                        replacement.QueueActionID = inserted;
                        replacement.ContextID = data.ContextID;
                        ActionOrderPublication.Emit(
                            em,
                            battle,
                            SchedulerFactKind.Inserted,
                            replacement,
                            position: closestPosition
                        );
                    }
                    return true;
                }
                case ActionControlKind.RemovePending:
                    return ActionQueueService.TryRemove(
                        em,
                        battle,
                        context,
                        request.TargetQueueActionID,
                        false
                    );
                case ActionControlKind.MovePending:
                    if (
                        !ActionQueueAlgorithms.Move<PlannedAction, EcsActionQueue>(
                            ref storage,
                            request.TargetQueueActionID,
                            request.Position
                        )
                    )
                        return false;
                    ActionOrderPublication.Emit(
                        em,
                        battle,
                        SchedulerFactKind.Moved,
                        pending[request.Position],
                        position: request.Position
                    );
                    return true;
                case ActionControlKind.Append:
                case ActionControlKind.InsertNext:
                case ActionControlKind.InsertAt:
                case ActionControlKind.InsertAfter:
                case ActionControlKind.ReplacePending:
                {
                    PlannedAction action = request.Action;
                    action.ReservedAP = 0;
                    action.Validity = request.RequiredScope;
                    if (action.Origin == ActionOrigin.PlayerPlanned)
                        action.Origin = ActionOrigin.Passive;
                    action.CausingExecutionID = request.CausingExecutionID;
                    if (!ActionQueueService.CanQueueAutomaticAttempt(em, battle, data, ref action))
                        return false;
                    int position =
                        request.Kind == ActionControlKind.Append
                            ? pending.Length
                            : request.Position;
                    if (request.Kind == ActionControlKind.InsertNext)
                        position = Math.Min(request.Position, pending.Length);
                    if (request.Kind == ActionControlKind.InsertAfter)
                    {
                        position = ActionQueueAlgorithms.Find<PlannedAction, EcsActionQueue>(
                            ref storage,
                            request.RelativeQueueActionID
                        );
                        if (position < 0)
                            return false;
                        position++;
                    }
                    if (request.Kind == ActionControlKind.ReplacePending)
                    {
                        position = ActionQueueAlgorithms.Find<PlannedAction, EcsActionQueue>(
                            ref storage,
                            request.TargetQueueActionID
                        );
                        var counter = em.GetComponentData<ActionSchedulerCounters>(battle);
                        if (
                            position < 0
                            || counter.NextQueueActionID == 0
                            || counter.NextQueueActionID == uint.MaxValue
                        )
                            return false;
                        ActionQueueService.TryRemove(
                            em,
                            battle,
                            context,
                            request.TargetQueueActionID,
                            false
                        );
                    }
                    return ActionQueueService.TryInsert(
                        em,
                        battle,
                        context,
                        action,
                        position,
                        SchedulerFactKind.Inserted,
                        out _
                    );
                }
                case ActionControlKind.ExtraAction:
                case ActionControlKind.ExtraTurn:
                {
                    Entity actor = request.Action.Source;
                    if (
                        phase != BattlePhase.Attacking
                        || !ActionQueueService.IsLivingFieldActor(em, actor, battle)
                    )
                        return false;
                    if (
                        request.Kind == ActionControlKind.ExtraAction
                        && !ActionQueueService.CanReceiveExtraAction(em, actor, battle)
                    )
                        return false;
                    if (data.Depth >= ActionQueueAlgorithms.MaximumContextDepth)
                    {
                        ActionQueueService.Fail(em, battle, SchedulerFailure.ContextDepth);
                        return false;
                    }
                    DynamicBuffer<PendingContextTransition> transitions =
                        em.GetBuffer<PendingContextTransition>(battle);
                    if (transitions.Length >= ActionQueueAlgorithms.MaximumControlsPerBoundary)
                    {
                        ActionQueueService.Fail(em, battle, SchedulerFailure.OperationLimit);
                        return false;
                    }
                    PendingContextTransition transition = new PendingContextTransition
                    {
                        RequestID = request.RequestID,
                        IssuerRuntimeID = request.OwnerRuntimeID,
                        Parent = context,

                        Player = em.GetComponentData<CardOwner>(actor).Player,
                        Character = actor,

                        Type =
                            request.Kind == ActionControlKind.ExtraAction
                                ? AttackingStageExecutionType.ExtraAction
                                : AttackingStageExecutionType.ExtraTurn,

                        CausingExecutionID = request.CausingExecutionID,
                        Validity = request.RequiredScope,
                    };

                    transitions.Add(transition);

                    ActionOrderPublication.EmitContextRequest(
                        em,
                        battle,
                        SchedulerFactKind.ContextTransitionQueued,
                        transition
                    );

                    return true;
                }
                case ActionControlKind.SkipTurn:
                case ActionControlKind.SkipStages:
                {
                    if (
                        !ActionQueueService.Belongs(em, request.TargetPlayer, battle)
                        || !em.HasComponent<PlayerTag>(request.TargetPlayer)
                    )
                        return false;
                    BattleStageMask mask =
                        request.Kind == ActionControlKind.SkipTurn
                            ? BattleStageMask.EntireTurn
                            : request.Stages;
                    if (mask == BattleStageMask.None || (mask & ~BattleStageMask.EntireTurn) != 0)
                        return false;
                    uint scope =
                        request.Kind == ActionControlKind.SkipStages
                        && request.TargetPlayer == data.ActingPlayer
                            ? data.ContextID
                            : 0;
                    em.GetBuffer<PendingStageSkip>(battle)
                        .Add(
                            new PendingStageSkip
                            {
                                Player = request.TargetPlayer,
                                RequestedBy = request.Action.Source,
                                IssuerRuntimeID = request.OwnerRuntimeID,
                                ContextID = scope,
                                Stages = mask,
                                Validity = request.RequiredScope,
                            }
                        );
                    return true;
                }
                case ActionControlKind.OfferInterruptSelection:
                {
                    if (
                        phase != BattlePhase.Planning
                        || pending.Length == 0
                        || !ActionQueueService.Belongs(em, request.TargetPlayer, battle)
                        || request.TargetPlayer == data.ActingPlayer
                        || !em.HasComponent<PlayerTag>(request.TargetPlayer)
                    )
                        return false;
                    var counter = em.GetComponentData<ActionSchedulerCounters>(battle);
                    if (counter.NextSelectionID == 0 || counter.NextSelectionID == uint.MaxValue)
                        return false;
                    var offers = em.GetBuffer<PendingInterruptSelection>(battle);
                    if (offers.Length >= ActionQueueAlgorithms.MaximumControlsPerBoundary)
                        return false;
                    offers.Add(
                        new PendingInterruptSelection
                        {
                            SelectionID = counter.NextSelectionID++,
                            ContextID = data.ContextID,
                            Player = request.TargetPlayer,
                            RequestedBy = request.Action.Source,
                            IssuerRuntimeID = request.OwnerRuntimeID,
                            PhaseEpoch = em.GetComponentData<BattlePhaseEpoch>(battle).Value,
                            Validity = request.RequiredScope,
                        }
                    );
                    em.SetComponentData(battle, counter);
                    return true;
                }
            }
            return false;
        }

        public static bool SelectInterrupt(
            EntityManager em,
            Entity battle,
            Entity player,
            uint selectionID,
            uint queueID
        )
        {
            if (
                !ActionQueueService.Healthy(em, battle)
                || !ActionQueueService.TryActive(em, battle, out Entity context, out var data)
                || em.GetComponentData<BattleState>(battle).Phase != BattlePhase.Planning
            )
                return false;
            var offers = em.GetBuffer<PendingInterruptSelection>(battle);
            for (int i = 0; i < offers.Length; i++)
            {
                var offer = offers[i];
                if (
                    offer.SelectionID != selectionID
                    || offer.Player != player
                    || CausalValidity.State(em, battle, offer.Validity) != ValidityState.Valid
                    || offer.ContextID != data.ContextID
                    || offer.PhaseEpoch != em.GetComponentData<BattlePhaseEpoch>(battle).Value
                )
                    continue;
                if (!ActionQueueService.TryRemove(em, battle, context, queueID, false))
                    return false;
                offers.RemoveAt(i);
                return true;
            }
            return false;
        }

        public static bool HasPendingChild(EntityManager em, Entity battle, Entity context)
        {
            if (!em.HasBuffer<PendingContextTransition>(battle))
                return false;
            foreach (var transition in em.GetBuffer<PendingContextTransition>(battle))
                if (transition.Parent == context &&
                    CausalValidity.State(em, battle, transition.Validity) != ValidityState.Invalid)
                    return true;
            return false;
        }
    }
}
