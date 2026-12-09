using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Presentation.Plans;
using Archeus.Battle.Presentation.Recipes;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Systems.Presentation;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class VisibleActionPlaybackTests
    {
        private static PresentationFact Fact(ulong sequence, SchedulerFactKind kind,
            uint queue = 0, uint execution = 0, int position = -1,
            ActionOutcome outcome = ActionOutcome.Queued)
        {
            return new PresentationFact
            {
                FactType = PresentationFactType.SchedulerTransition,
                FactMetadata = new PresentationFactMetadata { BattleRuntimeID = 1, Sequence = sequence },
                FactPayload = new PresentationFactPayload
                {
                    Scheduler = new SchedulerFactPayload
                    {
                        Kind = kind, ContextID = 1, QueueActionID = queue,
                        ExecutionID = execution, Position = position, Outcome = outcome,
                    },
                },
            };
        }

        private static Entity State(EntityManager em)
        {
            Entity entity = em.CreateEntity();
            var state = new BattlePresentationState { BattleRuntimeID = 1, Phase = BattlePhase.Planning };
            em.AddComponentData(entity, state);
            em.AddComponentData(entity, new BattleVisibleState { State = state, ActiveContextID = 1, PhaseEpoch = 1 });
            return entity;
        }

        private static Entity Boundary(EntityManager em, ulong sequence, BattlePhase phase, uint epoch)
        {
            Entity entity = em.CreateEntity();
            em.AddComponentData(entity, new PresentationPhaseBoundary
            {
                Sequence = sequence,
                VisibleState = new BattleVisibleState
                {
                    State = new BattlePresentationState { BattleRuntimeID = 1, Phase = phase },
                    ActiveContextID = 1, PhaseEpoch = epoch,
                },
            });
            return entity;
        }

        private static Entity Plan(EntityManager em, PresentationRecipe recipe, uint execution, ulong first, ulong last)
        {
            Entity entity = em.CreateEntity();
            em.AddComponentData(entity, new PresentationPlanPlaybackState { Status = PresentationPlanStatus.Ready });
            em.AddComponentObject(entity, new PresentationExecutionPlanReference
            {
                Plan = new PresentationExecutionPlan(1, execution, 0, 100, first, last,
                    recipe, null, null, null),
            });
            return entity;
        }

        private static void Complete(EntityManager em, Entity plan)
        {
            var state = em.GetComponentData<PresentationPlanPlaybackState>(plan);
            state.Status = PresentationPlanStatus.Completed;
            em.SetComponentData(plan, state);
        }

        [Test]
        public void QueueAndPhaseAdvanceOnlyAfterCorrespondingPlaybackCompletes()
        {
            using var world = new World("Visible queue playback");
            var em = world.EntityManager;
            Entity battle = State(em);
            var mirror = ActionOrderMirrorAccess.Get(em);
            var pending = mirror.PendingVisualTransitions;
            pending.Enqueue(Fact(8, SchedulerFactKind.QueueSeedStarted));
            pending.Enqueue(Fact(9, SchedulerFactKind.QueueSeedItem, 2, position: 0));
            pending.Enqueue(Fact(10, SchedulerFactKind.QueueSeedItem, 1, position: 1));
            Boundary(em, 11, BattlePhase.Attacking, 2);
            pending.Enqueue(Fact(12, SchedulerFactKind.Dequeued, 2, 1, outcome: ActionOutcome.AttemptStarted));
            pending.Enqueue(Fact(14, SchedulerFactKind.AttemptStarted, 2, 1, outcome: ActionOutcome.AttemptStarted));
            pending.Enqueue(Fact(15, SchedulerFactKind.Authorized, 2, 1, outcome: ActionOutcome.Authorized));
            pending.Enqueue(Fact(19, SchedulerFactKind.Completed, 2, 1, outcome: ActionOutcome.Completed));
            pending.Enqueue(Fact(20, SchedulerFactKind.Dequeued, 1, 2, outcome: ActionOutcome.AttemptStarted));
            pending.Enqueue(Fact(27, SchedulerFactKind.Completed, 1, 2, outcome: ActionOutcome.Completed));
            Boundary(em, 28, BattlePhase.TurnEnd, 3);
            var recipe = ScriptableObject.CreateInstance<PresentationRecipe>();
            try
            {
                Entity first = Plan(em, recipe, 1, 13, 18);
                Entity second = Plan(em, recipe, 2, 21, 26);
                var system = world.GetOrCreateSystemManaged<PresentationSchedulingSystem>();
                system.Update();
                Assert.That(em.GetComponentData<BattleVisibleState>(battle).State.Phase, Is.EqualTo(BattlePhase.Attacking));
                Assert.That(mirror.Visible.ActiveContext.Pending.Count, Is.EqualTo(2), "The seed must be complete at the phase boundary.");
                system.Update();
                Assert.That(mirror.Visible.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(2));
                Assert.That(em.GetComponentData<PresentationPlanPlaybackState>(first).Status, Is.EqualTo(PresentationPlanStatus.Running));
                system.Update();
                Assert.That(mirror.Visible.LastSequence, Is.EqualTo(12), "Interior and completion facts must wait while playback is running.");
                Assert.That(mirror.Visible.ActiveContext.Pending[0].QueueActionID, Is.EqualTo(1));
                Assert.That(em.GetComponentData<PresentationPlanPlaybackState>(second).Status, Is.EqualTo(PresentationPlanStatus.Ready));
                Complete(em, first);
                system.Update();
                Assert.That(em.Exists(first), Is.False);
                Assert.That(mirror.Visible.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(1));
                Assert.That(em.GetComponentData<PresentationPlanPlaybackState>(second).Status, Is.EqualTo(PresentationPlanStatus.Running));
                Assert.That(em.GetComponentData<BattleVisibleState>(battle).State.Phase, Is.EqualTo(BattlePhase.Attacking));
                Complete(em, second);
                system.Update();
                Assert.That(mirror.Visible.ActiveContext.Executing.HasValue, Is.False);
                Assert.That(mirror.Visible.ActiveContext.Pending, Is.Empty);
                Assert.That(em.GetComponentData<BattleVisibleState>(battle).State.Phase, Is.EqualTo(BattlePhase.TurnEnd));
                Assert.That(pending, Is.Empty);
            }
            finally { Object.DestroyImmediate(recipe); }
        }

        [Test]
        public void UncompiledPacketBlocksLaterQueueFactsAndPhaseBoundary()
        {
            using var world = new World("Uncompiled queue barrier");
            var em = world.EntityManager;
            Entity battle = State(em);
            var mirror = ActionOrderMirrorAccess.Get(em);
            var pending = mirror.PendingVisualTransitions;
            pending.Enqueue(Fact(1, SchedulerFactKind.QueueSeedStarted));
            pending.Enqueue(Fact(2, SchedulerFactKind.QueueSeedItem, 1, position: 0));
            Boundary(em, 3, BattlePhase.Attacking, 2);
            pending.Enqueue(Fact(4, SchedulerFactKind.Dequeued, 1, 1, outcome: ActionOutcome.AttemptStarted));
            pending.Enqueue(Fact(6, SchedulerFactKind.Completed, 1, 1, outcome: ActionOutcome.Completed));
            Boundary(em, 7, BattlePhase.TurnEnd, 3);
            Entity packet = em.CreateEntity();
            em.AddComponentData(packet, new PresentationActionPacket { BattleRuntimeID = 1, ActionExecutionID = 1, FirstSequence = 5 });
            var system = world.GetOrCreateSystemManaged<PresentationSchedulingSystem>();
            system.Update();
            system.Update();
            Assert.That(mirror.Visible.ActiveContext.Executing.Value.QueueActionID, Is.EqualTo(1));
            Assert.That(mirror.Visible.LastSequence, Is.EqualTo(4));
            Assert.That(pending.Count, Is.EqualTo(1));
            Assert.That(em.GetComponentData<BattleVisibleState>(battle).State.Phase, Is.EqualTo(BattlePhase.Attacking));
        }

        [Test]
        public void InterruptedRowIsRetainedBeforeSettlementWithoutAnAnimationPlan()
        {
            using var world = new World("Interrupted queue row");
            var em = world.EntityManager;
            State(em);
            var mirror = ActionOrderMirrorAccess.Get(em);
            var pending = mirror.PendingVisualTransitions;
            pending.Enqueue(Fact(1, SchedulerFactKind.QueueSeedStarted));
            pending.Enqueue(Fact(2, SchedulerFactKind.QueueSeedItem, 1, position: 0));
            pending.Enqueue(Fact(3, SchedulerFactKind.Dequeued, 1, 1, outcome: ActionOutcome.AttemptStarted));
            pending.Enqueue(Fact(5, SchedulerFactKind.Interrupted, 1, 1, outcome: ActionOutcome.Interrupted));
            pending.Enqueue(Fact(6, SchedulerFactKind.Inserted, 2, position: 0));
            pending.Enqueue(Fact(7, SchedulerFactKind.AttemptSettled, 1, 1, outcome: ActionOutcome.Interrupted));
            world.GetOrCreateSystemManaged<PresentationSchedulingSystem>().Update();
            Assert.That(mirror.Visible.ActiveContext.Executing.Value.Outcome, Is.EqualTo(ActionOutcome.Interrupted));
            Assert.That(pending.Count, Is.EqualTo(2), "Do not immediately erase the interruption row.");
        }
    }
}
