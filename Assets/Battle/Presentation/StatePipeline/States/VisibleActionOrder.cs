using System;
using System.Collections.Generic;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Scheduling;

namespace Archeus.Battle.Presentation.State
{
    public sealed class VisibleActionOrder
    {
        private readonly Dictionary<uint, VisibleActionContext> contexts = new();

        public IReadOnlyDictionary<uint, VisibleActionContext> Contexts => contexts;

        public ulong BattleID { get; private set; }

        public uint ActiveContextID { get; private set; }

        public ulong LastSequence { get; private set; }

        public ulong Revision { get; private set; }

        public bool SchedulerFailed { get; private set; }

        public VisibleActionContext ActiveContext =>
            contexts.TryGetValue(ActiveContextID, out var context) ? context : null;

        public void Reset()
        {
            contexts.Clear();

            BattleID = 0;
            ActiveContextID = 0;
            LastSequence = 0;
            SchedulerFailed = false;

            Revision++;
        }

        public void Apply(in PresentationFact fact)
        {
            if (fact.FactType != PresentationFactType.SchedulerTransition)
            {
                throw new ArgumentException("Expected a scheduler transition.");
            }

            ulong battleID = fact.FactMetadata.BattleRuntimeID;
            ulong sequence = fact.FactMetadata.Sequence;

            if (battleID == 0)
            {
                throw new InvalidOperationException("Invalid scheduler fact battle ID.");
            }

            if (BattleID != 0)
            {
                if (BattleID != battleID)
                {
                    throw new InvalidOperationException(
                        "Scheduler fact belongs to another battle."
                    );
                }

                if (sequence <= LastSequence)
                {
                    throw new InvalidOperationException(
                        $"Out-of-order scheduler fact: {sequence}. "
                            + $"Last applied sequence: {LastSequence}."
                    );
                }
            }

            ApplyTransition(fact.FactPayload.Scheduler);

            BattleID = battleID;
            LastSequence = sequence;

            Revision++;
        }

        private VisibleActionContext GetContext(uint contextID)
        {
            if (!contexts.TryGetValue(contextID, out var context))
            {
                throw new InvalidOperationException($"Visible context {contextID} does not exist.");
            }

            return context;
        }

        private VisibleActionContext GetOrCreateContext(SchedulerFactPayload fact)
        {
            if (fact.ContextID == 0)
            {
                throw new InvalidOperationException("Cannot create a visible context with ID 0.");
            }

            if (!contexts.TryGetValue(fact.ContextID, out var context))
            {
                context = new VisibleActionContext(fact);

                contexts.Add(context.ContextID, context);
            }

            return context;
        }

        private static ActionOrderItem CreateItem(SchedulerFactPayload fact)
        {
            return new ActionOrderItem
            {
                QueueActionID = fact.QueueActionID,
                ExecutionID = fact.ExecutionID,

                ContextID = fact.ContextID,

                SourceRuntimeID = fact.SourceRuntimeID,
                TargetRuntimeID = fact.TargetRuntimeID,

                CausingExecutionID = fact.CausingExecutionID,
                InheritedSourceRuntimeID = fact.InheritedSourceRuntimeID,

                DefinitionID = fact.DefinitionID,

                ActionType = fact.ActionType,
                Origin = fact.Origin,
                Outcome = fact.Outcome,
                TargetMode = fact.TargetMode,
            };
        }

        private void ApplyTransition(SchedulerFactPayload fact)
        {
            switch (fact.Kind)
            {
                case SchedulerFactKind.ContextActivated:
                    ActivateContext(fact);
                    break;

                case SchedulerFactKind.ContextSuspended:
                    SuspendContext(fact);
                    break;

                case SchedulerFactKind.ContextResumed:
                    ResumeContext(fact);
                    break;

                case SchedulerFactKind.ContextCompleted:
                    CompleteContext(fact);
                    break;

                case SchedulerFactKind.ContextTransitionQueued:
                    QueueContextRequest(fact);
                    break;

                case SchedulerFactKind.ContextTransitionDiscarded:
                    DiscardContextRequest(fact);
                    break;

                case SchedulerFactKind.QueueSeedStarted:
                    BeginQueueSeed(fact);
                    break;

                case SchedulerFactKind.QueueSeedItem:
                    InsertPending(GetContext(fact.ContextID), fact);
                    break;

                case SchedulerFactKind.Enqueued:
                case SchedulerFactKind.Inserted:
                case SchedulerFactKind.Removed:
                case SchedulerFactKind.Moved:
                    ApplyPendingMutation(fact);
                    break;

                case SchedulerFactKind.Dequeued:
                    BeginExecution(fact);
                    break;

                case SchedulerFactKind.AttemptStarted:
                case SchedulerFactKind.Authorized:
                case SchedulerFactKind.Interrupted:
                case SchedulerFactKind.Cancelled:
                    UpdateExecution(fact);
                    break;

                case SchedulerFactKind.Completed:
                case SchedulerFactKind.AttemptSettled:
                    FinishExecution(fact);
                    break;

                case SchedulerFactKind.Failed:
                    if (fact.ExecutionID == 0)
                        SchedulerFailed = true;
                    else
                        FinishExecution(fact);

                    break;

                case SchedulerFactKind.StageSkipped:
                    // Individual Removed facts describe queue removals.
                    // Phase boundaries describe the stage transition.
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(fact.Kind));
            }
        }

        private void BeginQueueSeed(SchedulerFactPayload fact)
        {
            var context = GetOrCreateContext(fact);

            if (context.Executing.HasValue)
            {
                throw new InvalidOperationException(
                    "Cannot seed a context during an active execution."
                );
            }

            context.PendingActions.Clear();

            context.HasQueueSeed = true;

            context.Status = AttackingStageExecutionStatus.Active;

            ActiveContextID = context.ContextID;
        }

        private static void InsertPending(VisibleActionContext context, SchedulerFactPayload fact)
        {
            if (!context.HasQueueSeed)
            {
                throw new InvalidOperationException(
                    "Cannot insert into an unseeded visible queue."
                );
            }

            if (fact.Position < 0 || fact.Position > context.PendingActions.Count)
            {
                throw new InvalidOperationException($"Invalid insertion position {fact.Position}.");
            }

            if (
                fact.QueueActionID == 0
                || context.PendingActions.Exists(item => item.QueueActionID == fact.QueueActionID)
                || context.Executing?.QueueActionID == fact.QueueActionID
            )
            {
                throw new InvalidOperationException(
                    $"Invalid or duplicate action {fact.QueueActionID}."
                );
            }

            context.PendingActions.Insert(fact.Position, CreateItem(fact));
        }

        private static int FindPending(VisibleActionContext context, uint queueActionID)
        {
            int index = context.PendingActions.FindIndex(item =>
                item.QueueActionID == queueActionID
            );

            if (index < 0)
            {
                throw new InvalidOperationException(
                    $"Pending action {queueActionID} was not found."
                );
            }

            return index;
        }

        private void ApplyPendingMutation(SchedulerFactPayload fact)
        {
            if (!contexts.TryGetValue(fact.ContextID, out var context) || !context.HasQueueSeed)
            {
                // Planning edits before the first queue seed are
                // represented through the authoritative mirror.
                return;
            }

            switch (fact.Kind)
            {
                case SchedulerFactKind.Enqueued:
                case SchedulerFactKind.Inserted:
                    InsertPending(context, fact);
                    break;

                case SchedulerFactKind.Removed:
                {
                    int index = FindPending(context, fact.QueueActionID);

                    context.PendingActions.RemoveAt(index);

                    break;
                }

                case SchedulerFactKind.Moved:
                {
                    int index = FindPending(context, fact.QueueActionID);

                    if (fact.Position < 0 || fact.Position >= context.PendingActions.Count)
                    {
                        throw new InvalidOperationException(
                            $"Invalid move position {fact.Position}."
                        );
                    }

                    ActionOrderItem item = context.PendingActions[index];

                    context.PendingActions.RemoveAt(index);

                    context.PendingActions.Insert(fact.Position, item);

                    break;
                }
            }
        }

        private void BeginExecution(SchedulerFactPayload fact)
        {
            var context = GetContext(fact.ContextID);

            if (!context.HasQueueSeed)
            {
                throw new InvalidOperationException("Cannot execute an unseeded queue.");
            }

            if (context.Executing.HasValue)
            {
                throw new InvalidOperationException("Context already has an executing action.");
            }

            if (fact.ExecutionID == 0)
            {
                throw new InvalidOperationException("Execution ID must not be zero.");
            }

            int index = FindPending(context, fact.QueueActionID);

            if (index != 0)
            {
                throw new InvalidOperationException(
                    "Dequeued action is not at the front of the queue."
                );
            }

            context.PendingActions.RemoveAt(index);

            context.Executing = CreateItem(fact);
        }

        private static void RequireExecution(
            VisibleActionContext context,
            SchedulerFactPayload fact
        )
        {
            if (
                !context.Executing.HasValue
                || context.Executing.Value.ExecutionID != fact.ExecutionID
                || context.Executing.Value.QueueActionID != fact.QueueActionID
            )
            {
                throw new InvalidOperationException(
                    $"Execution {fact.ExecutionID} does not match "
                        + $"the executing action in context {context.ContextID}."
                );
            }
        }

        private void UpdateExecution(SchedulerFactPayload fact)
        {
            var context = GetContext(fact.ContextID);

            RequireExecution(context, fact);

            context.Executing = CreateItem(fact);
        }

        private void FinishExecution(SchedulerFactPayload fact)
        {
            var context = GetContext(fact.ContextID);

            RequireExecution(context, fact);

            context.Executing = null;
        }

        private void QueueContextRequest(SchedulerFactPayload fact)
        {
            var parent = GetContext(fact.ParentContextID);

            if (
                fact.ContextRequestID == 0
                || parent.ChildRequests.Exists(request =>
                    request.RequestID == fact.ContextRequestID
                )
            )
            {
                throw new InvalidOperationException("Invalid or duplicate context request.");
            }

            parent.ChildRequests.Add(new VisibleContextRequest(fact));
        }

        private void ActivateContext(SchedulerFactPayload fact)
        {
            VisibleContextRequest request = null;

            if (fact.ContextRequestID != 0)
            {
                var parent = GetContext(fact.ParentContextID);

                request = parent.ChildRequests.Find(item =>
                    item.RequestID == fact.ContextRequestID
                );

                if (request == null || request.HasActivated)
                {
                    throw new InvalidOperationException(
                        "Context activation has no matching request."
                    );
                }
            }

            var context = GetOrCreateContext(fact);

            context.Status = AttackingStageExecutionStatus.Active;

            ActiveContextID = context.ContextID;

            if (request != null)
            {
                request.ChildContextID = context.ContextID;
            }
        }

        private void SuspendContext(SchedulerFactPayload fact)
        {
            var context = GetContext(fact.ContextID);

            context.Status = AttackingStageExecutionStatus.Suspended;

            if (ActiveContextID == context.ContextID)
            {
                ActiveContextID = 0;
            }
        }

        private void ResumeContext(SchedulerFactPayload fact)
        {
            var context = GetContext(fact.ContextID);

            context.Status = AttackingStageExecutionStatus.Active;

            ActiveContextID = context.ContextID;
        }

        private void CompleteContext(SchedulerFactPayload fact)
        {
            var context = GetContext(fact.ContextID);

            if (
                context.Executing.HasValue
                || context.PendingActions.Count != 0
                || context.ChildRequests.Count != 0
            )
            {
                throw new InvalidOperationException(
                    $"Context {context.ContextID} completed " + "with outstanding visible work."
                );
            }

            if (context.ParentContextID != 0)
            {
                var parent = GetContext(context.ParentContextID);

                parent.ChildRequests.RemoveAll(request =>
                    request.ChildContextID == context.ContextID
                );
            }

            context.Status = AttackingStageExecutionStatus.Completed;

            contexts.Remove(context.ContextID);

            if (ActiveContextID == context.ContextID)
            {
                ActiveContextID = 0;
            }
        }

        private void DiscardContextRequest(SchedulerFactPayload fact)
        {
            var parent = GetContext(fact.ParentContextID);

            int index = parent.ChildRequests.FindIndex(request =>
                request.RequestID == fact.ContextRequestID
            );

            if (index < 0 || parent.ChildRequests[index].HasActivated)
            {
                throw new InvalidOperationException("Discarded context request was not pending.");
            }

            parent.ChildRequests.RemoveAt(index);
        }
    }
}
