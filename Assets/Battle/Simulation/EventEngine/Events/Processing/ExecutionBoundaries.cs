using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Scheduling;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Systems.Events
{
    public partial struct BattleEventProcessingSystem
    {
        private static bool InActiveBoundary(uint activeBatch, uint independentBoundary, in EventExecutionData execution)
        {
            if (activeBatch != 0)
                return execution.DeathBatchID == activeBatch;
            return independentBoundary == 0 || execution.BoundaryID == independentBoundary;
        }

        private static bool HasBoundaryWork(uint boundary, in NativeList<EventFrame> frames,
            in NativeList<AbilityExecutionContinuation> continuations, ref BattleContext context)
        {
            foreach (var frame in frames)
                if (!frame.Completed && frame.Event.ExecutionData.BoundaryID == boundary)
                    return true;
            foreach (var continuation in continuations)
                if (continuation.BaseEmissionContext.ExecutionData.BoundaryID == boundary)
                    return true;
            foreach (var request in context.ExecutionRequests)
                if (request.WaitForBoundary == 0 && request.EmissionContext.ExecutionData.BoundaryID == boundary)
                    return true;
            foreach (var chained in context.ChainedEventQueue)
                if (chained.Event.ExecutionData.BoundaryID == boundary)
                    return true;
            return false;
        }

        private static bool HasDeathCandidate(uint boundary, ref BattleContext context)
        {
            foreach (var candidate in context.DeathCandidates)
                if (candidate.ExecutionData.BoundaryID == boundary)
                    return true;
            return false;
        }

        private static bool WaitsForBoundary(in BehaviourExecutionRequest request, uint activeBatch,
            in NativeList<EventFrame> frames, in NativeList<AbilityExecutionContinuation> continuations,
            ref BattleContext context)
        {
            uint boundary = request.WaitForBoundary;
            if (boundary == 0)
                return false;
            return activeBatch != 0 || HasDeathCandidate(boundary, ref context)
                || HasBoundaryWork(boundary, in frames, in continuations, ref context);
        }

        private bool AdvanceLifecycle(ref uint activeBatch, ref BattleContext context,
            in NativeList<EventFrame> frames, in NativeList<AbilityExecutionContinuation> continuations)
        {
            if (activeBatch != 0)
            {
                if (HasBoundaryWork(activeBatch, in frames, in continuations, ref context))
                    return false;
                activeBatch = 0;
                foreach (var notice in context.DeathNotifications)
                    context.ChainedEventQueue.Add(new ChainedBattleEvent { Event = notice });
                context.DeathNotifications.Clear();
                return true;
            }

            for (int i = 0; i < context.DeathCandidates.Length; i++)
            {
                uint boundary = context.DeathCandidates[i].ExecutionData.BoundaryID;
                if (HasBoundaryWork(boundary, in frames, in continuations, ref context))
                    continue;
                activeBatch = boundary;
                using var batch = new NativeList<DeathCandidateOrder>(Allocator.Temp);
                for (int j = 0; j < context.DeathCandidates.Length;)
                {
                    BattleEvent candidate = context.DeathCandidates[j];
                    if (candidate.ExecutionData.BoundaryID != boundary)
                    {
                        j++;
                        continue;
                    }
                    batch.Add(new DeathCandidateOrder { Event = candidate });
                    context.DeathCandidates.RemoveAt(j);
                }
                batch.Sort();
                foreach (var item in batch)
                {
                    var candidate = item.Event;
                    candidate.ExecutionData = new EventExecutionData { BoundaryID = boundary, DeathBatchID = boundary };
                    candidate.StructuralData.ParentFrameID = EventStructuralData.InvalidParentFrameID;
                    candidate.StructuralData.ValidityParentFrameID = EventStructuralData.InvalidParentFrameID;
                    context.ChainedEventQueue.Add(new ChainedBattleEvent { Event = candidate });
                }
                return true;
            }
            return false;
        }

        private struct DeathCandidateOrder : System.IComparable<DeathCandidateOrder>
        {
            public BattleEvent Event;
            public int CompareTo(DeathCandidateOrder other) =>
                Event.Payload.Lifecycle.CharacterID.CompareTo(other.Event.Payload.Lifecycle.CharacterID);
        }

        private static bool IsCommittedFact(BattleEventType type) => type is
            BattleEventType.DamageApplied or BattleEventType.DamageReceived or BattleEventType.EffectApplied
            or BattleEventType.EffectRemoved or BattleEventType.EffectExpired or BattleEventType.InterruptionOccurred
            or BattleEventType.EntityKilled or BattleEventType.EntityRevived or BattleEventType.ActionCompleted
            or BattleEventType.BehaviourExpired or BattleEventType.SkillExpired;

        private static bool IsLifecycleDecision(BattleEventType type) =>
            type is BattleEventType.DeathRequested or BattleEventType.DeathResolved;

        private static bool IsOrdinary(in BattleEvent evt) =>
            !evt.AllowDeadExecution && !IsCommittedFact(evt.Type) && !IsLifecycleDecision(evt.Type);

        private void CancelDeceasedWork(ref BattleContext context, ref NativeList<EventFrame> frames,
            ref NativeList<AbilityExecutionContinuation> continuations, uint activeBatch)
        {
            foreach (var owner in context.DeceasedOwners)
            {
                for (int i = 0; i < frames.Length; i++)
                {
                    ref var frame = ref frames.ElementAt(i);
                    if (frame.Completed || !IsOrdinary(in frame.Event))
                        continue;
                    if (frame.Event.Source == owner || frame.Event.ExecutionOwner == owner)
                    {
                        CausalValidity.Decide(context.CausalScopes, frame.Event.Validity, EventResolutionOutcome.Cancelled);
                        frame.Outcome = EventResolutionOutcome.Cancelled;
                        frame.Completed = true;
                    }
                }

                for (int i = context.ExecutionRequests.Length - 1; i >= 0; i--)
                {
                    var request = context.ExecutionRequests[i];
                    int parent = FindFrameIndexByID(in frames, request.EmissionContext.CurrentFrameID);
                    if (request.EmissionContext.AllowDeadExecution || (request.Owner != owner
                        && (request.Source != owner || (parent >= 0 && IsCommittedFact(frames[parent].Event.Type)))))
                        continue;
                    if (parent >= 0 && request.Phase == BattleEventPhase.PostResolution && request.WaitForBoundary == 0)
                        frames.ElementAt(parent).PendingPostRequests--;
                    context.ExecutionRequests.RemoveAt(i);
                }

                for (int i = continuations.Length - 1; i >= 0; i--)
                {
                    var continuation = continuations[i];
                    int parent = FindFrameIndexByID(in frames, continuation.ParentFrameID);
                    if (continuation.BaseEmissionContext.AllowDeadExecution || (continuation.Frame.BehaviourOwner != owner
                        && (continuation.Frame.Source != owner || (parent >= 0 && IsCommittedFact(frames[parent].Event.Type)))))
                        continue;
                    if (parent >= 0)
                        UnblockVMContinuation(ref frames.ElementAt(parent));
                    continuations.RemoveAt(i);
                }

                for (int i = context.ChainedEventQueue.Length - 1; i >= 0; i--)
                {
                    var evt = context.ChainedEventQueue[i].Event;
                    if (IsOrdinary(in evt) && (evt.Source == owner || evt.ExecutionOwner == owner))
                    {
                        CausalValidity.Decide(context.CausalScopes, evt.Validity, EventResolutionOutcome.Cancelled);
                        context.ChainedEventQueue.RemoveAt(i);
                    }
                }

                for (int i = 0; i < context.ActionExecutionStates.Length; i++)
                {
                    var action = context.ActionExecutionStates[i];
                    if (action.Source != owner || action.CompletionPublished
                        || (action.ProgramQueued && action.BoundaryID == activeBatch))
                        continue;
                    if (action.Outcome is ActionOutcome.Authorized or ActionOutcome.ConsequencesApplied or ActionOutcome.AttemptStarted)
                    {
                        action.Outcome = ActionOutcome.Cancelled;
                        context.ActionExecutionStates[i] = action;
                    }
                }
                ActionQueueService.CancelActorWork(context.Entities, context.Battle, owner);
            }
            context.DeceasedOwners.Clear();
            SettleInvalidFrames(ref context, ref frames);
            ActionControlProcessor.RejectInvalidRequests(context.Entities, context.Battle);
        }

        private static bool PublishActionCompletion(ref BattleContext context,
            in NativeList<EventFrame> frames, in NativeList<AbilityExecutionContinuation> continuations)
        {
            for (int i = 0; i < context.ActionExecutionStates.Length; i++)
            {
                var action = context.ActionExecutionStates[i];
                if (action.CompletionPublished || !action.ProgramQueued || action.BoundaryID == 0
                    || action.Outcome is not (ActionOutcome.Authorized or ActionOutcome.ConsequencesApplied)
                    || HasBoundaryWork(action.BoundaryID, in frames, in continuations, ref context)
                    || HasDeathCandidate(action.BoundaryID, ref context))
                    continue;

                foreach (var frame in frames)
                {
                    var evt = frame.Event;
                    if (evt.Type != BattleEventType.ActionPerformed || evt.ActionData.ActionExecutionID != action.ActionExecutionID)
                        continue;
                    evt.Type = BattleEventType.ActionCompleted;
                    evt.ExecutionData = default;
                    evt.StructuralData.ParentFrameID = EventStructuralData.InvalidParentFrameID;
                    evt.StructuralData.ValidityParentFrameID = EventStructuralData.InvalidParentFrameID;
                    context.ChainedEventQueue.Add(new ChainedBattleEvent { Event = evt });
                    action.CompletionPublished = true;
                    context.ActionExecutionStates[i] = action;
                    return true;
                }
            }
            return false;
        }
    }
}
