using System.Linq;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Presentation.State;
using Archeus.Game.BattleLoading;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class VisibleActionOrderLifecycleTests
    {
        private static PresentationFact Seed(ulong battle) => new PresentationFact
        {
            FactType = PresentationFactType.SchedulerTransition,
            FactMetadata = new PresentationFactMetadata { BattleRuntimeID = battle, Sequence = 1 },
            FactPayload = new PresentationFactPayload
            {
                Scheduler = new SchedulerFactPayload
                {
                    Kind = SchedulerFactKind.QueueSeedStarted,
                    ContextID = 1,
                    Position = -1,
                },
            },
        };

        private static Entity Boundary(EntityManager em, ulong battle)
        {
            Entity entity = em.CreateEntity();
            em.AddComponentData(entity, new PresentationPhaseBoundary
            {
                Sequence = 2,
                VisibleState = new BattleVisibleState
                {
                    State = new BattlePresentationState { BattleRuntimeID = battle },
                },
            });
            return entity;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TeardownClearsOwnedProjectionEvenWithoutAuthoritativeSnapshot(bool hasSnapshot)
        {
            using var world = new World("Visible order teardown");
            var em = world.EntityManager;
            var mirror = new ActionOrderMirror();
            em.AddComponentObject(em.CreateEntity(), mirror);
            if (hasSnapshot)
                mirror.State = new ActionOrderSnapshot { BattleID = 1 };
            mirror.Visible.Apply(Seed(1));
            mirror.Record(Seed(1).FactPayload.Scheduler);
            mirror.PendingVisualTransitions.Enqueue(Seed(1));
            // Deliberately inject a foreign pending fact to test scoped cleanup.
            mirror.PendingVisualTransitions.Enqueue(Seed(2));
            Entity own = Boundary(em, 1);
            Entity foreign = Boundary(em, 2);
            var revision = mirror.Visible.Revision;
            BattleTeardownService.ClearPresentation(world, 1);
            Assert.That(mirror.State, Is.Null);
            Assert.That(mirror.Visible.Contexts, Is.Empty);
            Assert.That(mirror.Visible.BattleID, Is.Zero);
            Assert.That(mirror.Visible.Revision, Is.GreaterThan(revision));
            Assert.That(mirror.Transitions, Is.Empty);
            Assert.That(mirror.PendingVisualTransitions.Select(f => f.FactMetadata.BattleRuntimeID),
                Is.EqualTo(new ulong[] { 2 }));
            Assert.That(em.Exists(own), Is.False);
            Assert.That(em.Exists(foreign), Is.True);
            Assert.That(world.IsCreated, Is.True);
        }

        [Test]
        public void TeardownPreservesAnotherBattlesMirrorAndBoundary()
        {
            using var world = new World("Foreign battle teardown");
            var em = world.EntityManager;
            var mirror = new ActionOrderMirror { State = new ActionOrderSnapshot { BattleID = 2 } };
            em.AddComponentObject(em.CreateEntity(), mirror);
            mirror.Visible.Apply(Seed(2));
            mirror.Record(Seed(2).FactPayload.Scheduler);
            mirror.PendingVisualTransitions.Enqueue(Seed(1));
            mirror.PendingVisualTransitions.Enqueue(Seed(2));
            Entity own = Boundary(em, 1);
            Entity foreign = Boundary(em, 2);
            var revision = mirror.Visible.Revision;
            BattleTeardownService.ClearPresentation(world, 1);
            Assert.That(mirror.State.BattleID, Is.EqualTo(2));
            Assert.That(mirror.Visible.BattleID, Is.EqualTo(2));
            Assert.That(mirror.Visible.Revision, Is.EqualTo(revision));
            Assert.That(mirror.Transitions.Count, Is.EqualTo(1));
            Assert.That(mirror.PendingVisualTransitions.Single().FactMetadata.BattleRuntimeID, Is.EqualTo(2));
            Assert.That(em.Exists(own), Is.False);
            Assert.That(em.Exists(foreign), Is.True);
        }

        [Test]
        public void ClearBattleBeforeSnapshotOrProjectionRemovesImportedFacts()
        {
            var mirror = new ActionOrderMirror();
            mirror.Record(Seed(1).FactPayload.Scheduler);
            mirror.PendingVisualTransitions.Enqueue(Seed(1));
            mirror.ClearBattle(1);
            Assert.That(mirror.State, Is.Null);
            Assert.That(mirror.Visible.BattleID, Is.Zero);
            Assert.That(mirror.PendingVisualTransitions, Is.Empty);
            Assert.That(mirror.Transitions, Is.Empty);
        }
    }
}
