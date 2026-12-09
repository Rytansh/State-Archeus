using System;
using System.Linq;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using NUnit.Framework;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class VisibleActionOrderTests
    {
        private static PresentationFact Fact(
            ulong sequence, SchedulerFactKind kind,
            uint context = 1, uint queue = 0, uint execution = 0,
            int position = -1, ActionOutcome outcome = ActionOutcome.Queued,
            uint parent = 0, ulong request = 0,
            AttackingStageExecutionType type = AttackingStageExecutionType.NormalTurn,
            uint actor = 0, uint cause = 0, ulong battle = 1, uint definition = 0,
            ActionTargetMode targetMode = ActionTargetMode.SingleEnemy)
        {
            return new PresentationFact
            {
                FactType = PresentationFactType.SchedulerTransition,
                FactMetadata = new PresentationFactMetadata
                {
                    BattleRuntimeID = battle,
                    Sequence = sequence,
                    ActionExecutionID = execution,
                },
                FactPayload = new PresentationFactPayload
                {
                    Scheduler = new SchedulerFactPayload
                    {
                        Kind = kind, ContextID = context, ParentContextID = parent,
                        QueueActionID = queue, ExecutionID = execution,
                        ContextRequestID = request, ContextType = type,
                        Position = position, Outcome = outcome,
                        SourceRuntimeID = actor, CausingExecutionID = cause,
                        PlayerID = 10, DefinitionID = definition, TargetMode = targetMode,
                    },
                },
            };
        }

        private static VisibleActionOrder Seed(params uint[] ids)
        {
            var order = new VisibleActionOrder();
            order.Apply(Fact(1, SchedulerFactKind.ContextActivated));
            order.Apply(Fact(2, SchedulerFactKind.QueueSeedStarted));
            for (int i = 0; i < ids.Length; i++)
                order.Apply(Fact((ulong)(3 + i), SchedulerFactKind.QueueSeedItem,
                    queue: ids[i], position: i));
            return order;
        }

        private static void AssertPending(VisibleActionOrder order, params uint[] ids) =>
            Assert.That(order.ActiveContext.Pending.Select(x => x.QueueActionID).ToArray(),
                Is.EqualTo(ids));

        [Test]
        public void ReorderedQueueExecutesInSeedOrder()
        {
            var order = new VisibleActionOrder();
            order.Apply(Fact(2, SchedulerFactKind.ContextActivated));
            order.Apply(Fact(5, SchedulerFactKind.Enqueued, queue: 1, position: 0));
            order.Apply(Fact(6, SchedulerFactKind.Enqueued, queue: 2, position: 1));
            order.Apply(Fact(7, SchedulerFactKind.Moved, queue: 1, position: 1));
            Assert.That(order.ActiveContext.HasQueueSeed, Is.False);
            AssertPending(order);
            order.Apply(Fact(8, SchedulerFactKind.QueueSeedStarted));
            order.Apply(Fact(9, SchedulerFactKind.QueueSeedItem, queue: 2, position: 0));
            order.Apply(Fact(10, SchedulerFactKind.QueueSeedItem, queue: 1, position: 1));
            AssertPending(order, 2, 1);
            order.Apply(Fact(12, SchedulerFactKind.Dequeued, queue: 2, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(14, SchedulerFactKind.AttemptStarted, queue: 2, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(15, SchedulerFactKind.Authorized, queue: 2, execution: 1,
                outcome: ActionOutcome.Authorized));
            Assert.That(order.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(2));
            Assert.That(order.ActiveContext.Executing.Value.Outcome, Is.EqualTo(ActionOutcome.Authorized));
            AssertPending(order, 1);
            order.Apply(Fact(19, SchedulerFactKind.Completed, queue: 2, execution: 1,
                outcome: ActionOutcome.Completed));
            Assert.That(order.ActiveContext.Executing.HasValue, Is.False);
            order.Apply(Fact(20, SchedulerFactKind.Dequeued, queue: 1, execution: 2,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(22, SchedulerFactKind.AttemptStarted, queue: 1, execution: 2,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(23, SchedulerFactKind.Authorized, queue: 1, execution: 2,
                outcome: ActionOutcome.Authorized));
            Assert.That(order.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(1));
            AssertPending(order);
            order.Apply(Fact(27, SchedulerFactKind.Completed, queue: 1, execution: 2,
                outcome: ActionOutcome.Completed));
            order.Apply(Fact(29, SchedulerFactKind.ContextCompleted));
            Assert.That(order.Contexts, Is.Empty);
            Assert.That(order.ActiveContextID, Is.Zero);
        }

        [Test]
        public void EmptyQueueSeedEstablishesContext()
        {
            var order = new VisibleActionOrder();
            // A seed can establish a context after ordinary planning reversion.
            order.Apply(Fact(8, SchedulerFactKind.QueueSeedStarted));
            Assert.That(order.ActiveContext.HasQueueSeed, Is.True);
            AssertPending(order);
            order.Apply(Fact(9, SchedulerFactKind.ContextCompleted));
            Assert.That(order.Contexts, Is.Empty);
        }

        [Test]
        public void InsertMoveAndRemoveUsePendingIndicesAndPreserveIdentity()
        {
            var order = Seed(1, 2, 3);
            order.Apply(Fact(6, SchedulerFactKind.Dequeued, queue: 1, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(7, SchedulerFactKind.Inserted, queue: 4, position: 1,
                actor: 102, cause: 1, definition: 123, targetMode: ActionTargetMode.AllEnemies));
            AssertPending(order, 2, 4, 3);
            order.Apply(Fact(8, SchedulerFactKind.Moved, queue: 4, position: 0));
            AssertPending(order, 4, 2, 3);
            order.Apply(Fact(9, SchedulerFactKind.Moved, queue: 4, position: 2));
            AssertPending(order, 2, 3, 4);
            order.Apply(Fact(10, SchedulerFactKind.Removed, queue: 3,
                outcome: ActionOutcome.Cancelled));
            AssertPending(order, 2, 4);
            var item = order.ActiveContext.Pending[1];
            Assert.That(item.DefinitionID, Is.EqualTo(123));
            Assert.That(item.TargetMode, Is.EqualTo(ActionTargetMode.AllEnemies));
            Assert.That(item.CausingExecutionID, Is.EqualTo(1));
            Assert.That(order.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(1));
        }

        [TestCase(SchedulerFactKind.Interrupted, ActionOutcome.Interrupted)]
        [TestCase(SchedulerFactKind.Cancelled, ActionOutcome.Cancelled)]
        public void InterruptedOrCancelledAttemptRemainsUntilSettled(
            SchedulerFactKind kind, ActionOutcome outcome)
        {
            var order = Seed(1, 2);
            order.Apply(Fact(5, SchedulerFactKind.Dequeued, queue: 1, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(6, kind, queue: 1, execution: 1, outcome: outcome));
            Assert.That(order.ActiveContext.Executing.Value.Outcome, Is.EqualTo(outcome));
            if (kind == SchedulerFactKind.Interrupted)
            {
                order.Apply(Fact(7, SchedulerFactKind.Inserted, queue: 3, position: 0, cause: 1));
                AssertPending(order, 3, 2);
            }
            order.Apply(Fact(8, SchedulerFactKind.AttemptSettled, queue: 1, execution: 1,
                outcome: outcome));
            Assert.That(order.ActiveContext.Executing.HasValue, Is.False);
            if (kind == SchedulerFactKind.Interrupted)
            {
                order.Apply(Fact(9, SchedulerFactKind.Dequeued, queue: 3, execution: 2,
                    outcome: ActionOutcome.AttemptStarted));
                Assert.That(order.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(3));
                AssertPending(order, 2);
            }
        }

        [TestCase(AttackingStageExecutionType.ExtraAction)]
        [TestCase(AttackingStageExecutionType.ExtraTurn)]
        public void ChildCompletesAndParentReseedPreservesOtherRequests(AttackingStageExecutionType type)
        {
            var order = Seed(1, 2);
            var parent = order.ActiveContext;
            order.Apply(Fact(5, SchedulerFactKind.ContextTransitionQueued, context: 0,
                parent: 1, request: 12, type: type, actor: 102));
            order.Apply(Fact(6, SchedulerFactKind.ContextTransitionQueued, context: 0,
                parent: 1, request: 13, type: AttackingStageExecutionType.ExtraAction, actor: 103));
            var request = parent.PendingChildren[0];
            Assert.That(request.HasActivated, Is.False);
            order.Apply(Fact(7, SchedulerFactKind.ContextSuspended));
            order.Apply(Fact(8, SchedulerFactKind.ContextActivated, context: 2,
                parent: 1, request: 12, type: type, actor: 102));
            Assert.That(parent.Status, Is.EqualTo(AttackingStageExecutionStatus.Suspended));
            Assert.That(parent.Pending.Select(x => x.QueueActionID), Is.EqualTo(new uint[] { 1, 2 }));
            Assert.That(parent.PendingChildren[0], Is.SameAs(request));
            Assert.That(request.ChildContextID, Is.EqualTo(2));
            Assert.That(order.ActiveContext.Type, Is.EqualTo(type));
            Assert.That(order.ActiveContext.HasQueueSeed, Is.False);
            order.Apply(Fact(9, SchedulerFactKind.Enqueued, context: 2, queue: 3, position: 0));
            AssertPending(order);
            order.Apply(Fact(10, SchedulerFactKind.QueueSeedStarted, context: 2, parent: 1, type: type));
            order.Apply(Fact(11, SchedulerFactKind.QueueSeedItem, context: 2, queue: 3, position: 0));
            order.Apply(Fact(12, SchedulerFactKind.Dequeued, context: 2, queue: 3, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(13, SchedulerFactKind.Completed, context: 2, queue: 3, execution: 1,
                outcome: ActionOutcome.Completed));
            order.Apply(Fact(14, SchedulerFactKind.ContextCompleted, context: 2, parent: 1, type: type));
            Assert.That(order.ActiveContextID, Is.Zero, "Only ContextResumed activates the parent.");
            Assert.That(order.Contexts.ContainsKey(2), Is.False);
            order.Apply(Fact(15, SchedulerFactKind.ContextResumed));
            order.Apply(Fact(16, SchedulerFactKind.QueueSeedStarted));
            order.Apply(Fact(17, SchedulerFactKind.QueueSeedItem, queue: 1, position: 0));
            order.Apply(Fact(18, SchedulerFactKind.QueueSeedItem, queue: 2, position: 1));
            Assert.That(order.ActiveContext, Is.SameAs(parent));
            AssertPending(order, 1, 2);
            Assert.That(parent.PendingChildren.Select(x => x.RequestID), Is.EqualTo(new ulong[] { 13 }));
            order.Apply(Fact(19, SchedulerFactKind.ContextTransitionDiscarded, context: 0,
                parent: 1, request: 13));
            Assert.That(parent.PendingChildren, Is.Empty);
        }

        [Test]
        public void NestedChildResumesImmediateParentNotRoot()
        {
            var order = Seed(1);
            order.Apply(Fact(4, SchedulerFactKind.ContextTransitionQueued, context: 0,
                parent: 1, request: 12, type: AttackingStageExecutionType.ExtraAction));
            order.Apply(Fact(5, SchedulerFactKind.ContextSuspended));
            order.Apply(Fact(6, SchedulerFactKind.ContextActivated, context: 2,
                parent: 1, request: 12, type: AttackingStageExecutionType.ExtraAction));
            order.Apply(Fact(7, SchedulerFactKind.QueueSeedStarted, context: 2, parent: 1));
            order.Apply(Fact(8, SchedulerFactKind.ContextTransitionQueued, context: 0,
                parent: 2, request: 13, type: AttackingStageExecutionType.ExtraTurn));
            order.Apply(Fact(9, SchedulerFactKind.ContextSuspended, context: 2));
            order.Apply(Fact(10, SchedulerFactKind.ContextActivated, context: 3,
                parent: 2, request: 13, type: AttackingStageExecutionType.ExtraTurn));
            order.Apply(Fact(11, SchedulerFactKind.QueueSeedStarted, context: 3, parent: 2));
            order.Apply(Fact(12, SchedulerFactKind.ContextCompleted, context: 3, parent: 2));
            order.Apply(Fact(13, SchedulerFactKind.ContextResumed, context: 2));
            Assert.That(order.ActiveContextID, Is.EqualTo(2));
            Assert.That(order.Contexts[1].Status, Is.EqualTo(AttackingStageExecutionStatus.Suspended));
            Assert.That(order.Contexts[2].PendingChildren, Is.Empty);
            Assert.That(order.Contexts[1].PendingChildren.Single().ChildContextID, Is.EqualTo(2));
            order.Apply(Fact(14, SchedulerFactKind.ContextCompleted, context: 2, parent: 1));
            order.Apply(Fact(15, SchedulerFactKind.ContextResumed));
            Assert.That(order.ActiveContextID, Is.EqualTo(1));
            Assert.That(order.Contexts.Count, Is.EqualTo(1));
            AssertPending(order, 1);
        }

        [Test]
        public void DiscardedRequestDoesNotChangeParentActions()
        {
            var order = Seed(1);
            order.Apply(Fact(4, SchedulerFactKind.ContextTransitionQueued, context: 0,
                parent: 1, request: 12, type: AttackingStageExecutionType.ExtraAction));
            order.Apply(Fact(5, SchedulerFactKind.ContextTransitionDiscarded, context: 0,
                parent: 1, request: 12));
            Assert.That(order.ActiveContext.PendingChildren, Is.Empty);
            AssertPending(order, 1);
        }

        [Test]
        public void InvalidFactsAreRejectedWithoutAdvancingSequence()
        {
            var order = Seed(1, 2);
            var revision = order.Revision;
            Assert.Throws<InvalidOperationException>(() => order.Apply(Fact(4, SchedulerFactKind.Removed, queue: 1)));
            Assert.Throws<InvalidOperationException>(() => order.Apply(Fact(5, SchedulerFactKind.Removed, queue: 1, battle: 2)));
            Assert.Throws<InvalidOperationException>(() => order.Apply(Fact(5, SchedulerFactKind.Inserted, queue: 3, position: 99)));
            Assert.Throws<InvalidOperationException>(() => order.Apply(Fact(5, SchedulerFactKind.Inserted, queue: 1, position: 0)));
            Assert.Throws<InvalidOperationException>(() => order.Apply(Fact(5, SchedulerFactKind.Dequeued, queue: 2, execution: 1)));
            Assert.That(order.LastSequence, Is.EqualTo(4));
            Assert.That(order.Revision, Is.EqualTo(revision));
            AssertPending(order, 1, 2);
            order.Apply(Fact(5, SchedulerFactKind.Dequeued, queue: 1, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            Assert.Throws<InvalidOperationException>(() => order.Apply(Fact(6, SchedulerFactKind.Completed, queue: 1, execution: 99)));
            Assert.That(order.ActiveContext.Executing.Value.ExecutionID, Is.EqualTo(1));
            Assert.That(order.LastSequence, Is.EqualTo(5));
        }

        [Test]
        public void ExecutionFailureIsDistinctFromSchedulerFailure()
        {
            var order = Seed(1, 2);
            order.Apply(Fact(5, SchedulerFactKind.Dequeued, queue: 1, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(6, SchedulerFactKind.Failed, queue: 1, execution: 1,
                outcome: ActionOutcome.Failed));
            Assert.That(order.ActiveContext.Executing.HasValue, Is.False);
            Assert.That(order.SchedulerFailed, Is.False);
            order.Apply(Fact(7, SchedulerFactKind.Failed, context: 0, outcome: ActionOutcome.Failed));
            Assert.That(order.SchedulerFailed, Is.True);
            AssertPending(order, 2);
        }

        [Test]
        public void ResetClearsHistoricalStateAndAllowsReusedIdentities()
        {
            var order = Seed(1, 2);
            order.Apply(Fact(5, SchedulerFactKind.Dequeued, queue: 1, execution: 1,
                outcome: ActionOutcome.AttemptStarted));
            order.Apply(Fact(6, SchedulerFactKind.ContextTransitionQueued, context: 0,
                parent: 1, request: 12, type: AttackingStageExecutionType.ExtraAction));
            order.Apply(Fact(7, SchedulerFactKind.Failed, context: 0, outcome: ActionOutcome.Failed));
            var revision = order.Revision;
            order.Reset();
            Assert.That(order.BattleID, Is.Zero);
            Assert.That(order.ActiveContextID, Is.Zero);
            Assert.That(order.LastSequence, Is.Zero);
            Assert.That(order.Contexts, Is.Empty);
            Assert.That(order.SchedulerFailed, Is.False);
            Assert.That(order.Revision, Is.GreaterThan(revision));
            order.Apply(Fact(1, SchedulerFactKind.QueueSeedStarted));
            order.Apply(Fact(2, SchedulerFactKind.QueueSeedItem, queue: 1, position: 0));
            AssertPending(order, 1);
        }
    }
}
