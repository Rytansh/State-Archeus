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

        private static bool WaitsForBoundary(in BehaviourExecutionRequest request, uint activeBatch,
            ref BattleContext context)
        {
            uint boundary = request.WaitForBoundary;
            return boundary != 0 && (activeBatch != 0 || context.Work.HasDeath(boundary)
                || context.Work.HasBoundary(boundary));
        }

        private static void CompleteFrame(ref EventFrame frame, ref BattleContext context)
        {
            if (frame.Completed)
                return;
            frame.Completed = true;
            context.Work.RemoveFrame(in frame.Event.ExecutionData);
        }

        private static void RemoveContinuation(ref NativeList<AbilityExecutionContinuation> continuations,
            int index, ref BattleContext context)
        {
            ref var continuation = ref continuations.ElementAt(index);
            if (continuation.Detached)
                context.Work.RemoveDetached(continuation.BaseEmissionContext.ExecutionData.BoundaryID);
            ulong instanceID = continuation.Request.EmissionContext.BehaviourInstanceID;
            if (instanceID != 0)
                context.SuspendedBehaviours.Remove(instanceID);
            continuations.RemoveAt(index);
        }

        private static bool AdvanceLifecycle(ref uint activeBatch, ref BattleContext context)
        {
            if (activeBatch != 0)
            {
                if (context.Work.HasBoundary(activeBatch))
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
                if (context.Work.HasBoundary(boundary))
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
                    context.Work.RemoveDeath(boundary);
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
            or BattleEventType.BehaviourExpired or BattleEventType.SkillExpired or BattleEventType.HealingApplied;

        private static bool IsLifecycleDecision(BattleEventType type) =>
            type is BattleEventType.DeathRequested or BattleEventType.DeathResolved;

        private static bool IsHistorical(in BattleEvent evt) =>
            IsCommittedFact(evt.Type) || IsLifecycleDecision(evt.Type);

        private static bool InvalidDeadActor(EntityManager entities, in BattleEvent evt, Entity actor) =>
            CharacterLifecycle.IsDead(entities, actor) && (evt.ExecutionOwner != actor
                || evt.DeathAuthorizationOrdinal == 0
                || evt.DeathAuthorizationOrdinal != CharacterLifecycle.DeathOrdinal(entities, actor));

        private static bool CancelForDeath(EntityManager entities, in BattleEvent evt, Entity deceased) =>
            !IsHistorical(in evt) && (evt.Source == deceased || evt.ExecutionOwner == deceased)
            && InvalidDeadActor(entities, in evt, deceased);

        private static void CloseUnstartedGate(ref BattleContext context, in BattleEvent evt)
        {
            // Only the event that owns an unstarted gate may close it. An ordinary child
            // can carry its action's validity, but death does not revoke authorized history.
            var scope = InterceptionPolicy.Scope(evt.Type) switch
            {
                InterruptionScope.Action => CausalScope.Action(evt.ActionData.ActionExecutionID),
                InterruptionScope.Operation => CausalScope.Operation(evt.ExecutionData.OperationID),
                _ => default,
            };
            if (scope.Key != 0 && scope.Key == evt.Validity.Key)
                CausalValidity.Decide(context.CausalScopes, scope, EventResolutionOutcome.Cancelled);
        }

        private void CancelDeceasedWork(ref BattleContext context, ref NativeList<EventFrame> frames,
            ref NativeList<AbilityExecutionContinuation> continuations, uint activeBatch)
        {
            foreach (var owner in context.DeceasedOwners)
            {
                for (int i = 0; i < frames.Length; i++)
                {
                    ref var frame = ref frames.ElementAt(i);
                    if (frame.Completed || !CancelForDeath(context.Entities, in frame.Event, owner))
                        continue;
                    CloseUnstartedGate(ref context, in frame.Event);
                    frame.Outcome = EventResolutionOutcome.Cancelled;
                    CompleteFrame(ref frame, ref context);
                }

                for (int i = context.ExecutionRequests.Length - 1; i >= 0; i--)
                {
                    var request = context.ExecutionRequests[i];
                    int parent = FindFrameIndexByID(in frames, request.EmissionContext.CurrentFrameID);
                    if (request.Owner != owner
                        && (request.Source != owner || (parent >= 0 && IsCommittedFact(frames.ElementAt(parent).Event.Type))))
                        continue;
                    if (parent >= 0 && request.Phase == BattleEventPhase.PostResolution && request.WaitForBoundary == 0)
                        frames.ElementAt(parent).PendingPostRequests--;
                    context.ExecutionRequests.RemoveAt(i);
                }

                for (int i = continuations.Length - 1; i >= 0; i--)
                {
                    ref var continuation = ref continuations.ElementAt(i);
                    int parent = FindFrameIndexByID(in frames, continuation.ParentFrameID);
                    if (continuation.Frame.BehaviourOwner != owner && continuation.Frame.GameplaySource != owner)
                        continue;
                    if (parent >= 0)
                        UnblockVMContinuation(ref frames.ElementAt(parent));
                    RemoveContinuation(ref continuations, i, ref context);
                }

                for (int i = context.ChainedEventQueue.Length - 1; i >= 0; i--)
                {
                    var evt = context.ChainedEventQueue[i].Event;
                    if (CancelForDeath(context.Entities, in evt, owner))
                    {
                        CloseUnstartedGate(ref context, in evt);
                        context.ChainedEventQueue.RemoveAt(i);
                    }
                }

                for (int i = 0; i < context.ActionExecutionStates.Length; i++)
                {
                    var action = context.ActionExecutionStates[i];
                    if (action.Source != owner || action.CompletionPublished
                        || (action.ProgramFinished && action.BoundaryID == activeBatch))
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

        private bool PublishActionCompletion(ref BattleContext context, in NativeList<EventFrame> frames,
            RefRW<BattleEventFrameIDCounter> frameCounter, ref uint independentBoundary)
        {
            for (int i = 0; i < context.ActionExecutionStates.Length; i++)
            {
                var action = context.ActionExecutionStates[i];
                if (action.CompletionPublished || !action.ProgramFinished || action.BoundaryID == 0
                    || action.Outcome is not (ActionOutcome.Authorized or ActionOutcome.ConsequencesApplied)
                    || context.Work.HasBoundary(action.BoundaryID) || context.Work.HasDeath(action.BoundaryID))
                    continue;

                int frameIndex = FindFrameIndexByID(in frames, action.PerformedFrameID);
                if (frameIndex < 0 || !CanAllocateFrames(frameCounter, 1, ref context))
                {
                    ActionQueueService.Fail(context.Entities, context.Battle, SchedulerFailure.EventEngineUnsettled);
                    return false;
                }
                var evt = frames[frameIndex].Event;
                independentBoundary = RetrieveNextFrameID(frameCounter);
                evt.Type = BattleEventType.ActionCompleted;
                evt.ExecutionData = new EventExecutionData { BoundaryID = independentBoundary };
                evt.StructuralData.ParentFrameID = EventStructuralData.InvalidParentFrameID;
                evt.StructuralData.ValidityParentFrameID = EventStructuralData.InvalidParentFrameID;
                context.ChainedEventQueue.Add(new ChainedBattleEvent { Event = evt });
                action.CompletionPublished = true;
                context.ActionExecutionStates[i] = action;
                return true;
            }
            return false;
        }
    }
}
