using System.Linq;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Systems.Presentation;
using Archeus.Game.Bootstrap;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class VisibleActionRecoveryTests
    {
        private static void Connect(World world, BattlePresentationBridge bridge)
        {
            Entity reference = world.EntityManager.CreateEntity();
            world.EntityManager.AddComponentObject(reference, new BattlePresentationBridgeReference { Bridge = bridge });
        }

        private static void ImportFacts(SchedulerTestFixture f, World presentation)
        {
            f.World.GetOrCreateSystemManaged<PresentationFactExportSystem>().Update();
            presentation.GetOrCreateSystemManaged<PresentationFactImportSystem>().Update();
            presentation.GetOrCreateSystemManaged<ActionOrderFactImportSystem>().Update();
        }

        private static void ApplyFacts(ActionOrderMirror mirror)
        {
            while (mirror.PendingVisualTransitions.Count != 0)
            {
                mirror.Visible.Apply(mirror.PendingVisualTransitions.Peek());
                mirror.PendingVisualTransitions.Dequeue();
            }
        }

        [TestCase(ActionControlKind.ExtraAction, BattlePhase.Planning)]
        [TestCase(ActionControlKind.ExtraTurn, BattlePhase.Drawing)]
        public void ReversionRebuildsSuspendedParentAndBothChildRequestIdentities(ActionControlKind kind, BattlePhase phase)
        {
            using var f = new SchedulerTestFixture(false);
            using var presentation = new World("Nested queue recovery");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(f.World, bridge);
            Connect(presentation, bridge);
            f.EM.AddComponentData(f.Battle, new PresentationStateRevision());
            f.World.GetOrCreateSystemManaged<PresentationSnapshotExportSystem>().Update();
            var snapshots = presentation.GetOrCreateSystemManaged<PresentationSnapshotImportSystem>();
            snapshots.Update();
            uint rootID = f.ContextID;
            uint rootAction = f.Plan(f.Mei, f.Enemy);
            f.Commit();
            ulong activeRequest = f.Apply(f.Control(kind, f.Harun));
            ulong waitingRequest = f.Apply(f.Control(ActionControlKind.ExtraAction, f.Toma));
            f.Phases.Update(f.World.Unmanaged);
            uint childID = f.ContextID;
            Assert.That(childID, Is.Not.EqualTo(rootID));
            Assert.That(f.EM.GetComponentData<BattleState>(f.Battle).Phase, Is.EqualTo(phase));
            uint revision = f.Snapshot.Open();
            if (phase == BattlePhase.Planning)
                f.Plan(f.Harun, f.Enemy);

            ImportFacts(f, presentation);
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            ApplyFacts(mirror);
            ulong sequenceBefore = mirror.Visible.LastSequence;
            Assert.That(mirror.Visible.Contexts[rootID].PendingChildren.Count, Is.EqualTo(2));
            Assert.That(f.Snapshot.Snapshots.TryRevert(f.Player, revision), Is.True);
            presentation.GetOrCreateSystemManaged<PresentationStageReversionSystem>().Update();
            Assert.That(mirror.Visible.Contexts, Is.Empty);
            f.World.GetOrCreateSystemManaged<PresentationStateRecoverySystem>().Update();
            snapshots.Update();
            ImportFacts(f, presentation);
            ApplyFacts(mirror);

            Assert.That(mirror.Visible.ActiveContextID, Is.EqualTo(childID));
            Assert.That(mirror.Visible.LastSequence, Is.GreaterThan(sequenceBefore));
            var parent = mirror.Visible.Contexts[rootID];
            Assert.That(parent.Status, Is.EqualTo(AttackingStageExecutionStatus.Suspended));
            Assert.That(parent.Pending.Select(x => x.QueueActionID), Is.EqualTo(new[] { rootAction }));
            Assert.That(parent.PendingChildren.Select(x => x.RequestID), Is.EqualTo(new[] { activeRequest, waitingRequest }));
            Assert.That(parent.PendingChildren[0].ChildContextID, Is.EqualTo(childID));
            Assert.That(parent.PendingChildren[1].HasActivated, Is.False);
            Assert.That(mirror.Visible.ActiveContext.HasQueueSeed, Is.False);
            Assert.That(mirror.State.Contexts.Single(x => x.ContextID == childID).Pending, Is.Empty);
            // The restored child must be able to commit and reseed without losing the parent.
            if (phase == BattlePhase.Planning)
            {
                f.Plan(f.Harun, f.Enemy);
                f.Commit();
                ImportFacts(f, presentation);
                ApplyFacts(mirror);
                Assert.That(mirror.Visible.ActiveContext.HasQueueSeed, Is.True);
                Assert.That(mirror.Visible.ActiveContext.Pending.Count, Is.EqualTo(1));
                Assert.That(mirror.Visible.Contexts[rootID].Pending[0].QueueActionID, Is.EqualTo(rootAction));
                f.RunAction();
                f.FinishStage();
                ImportFacts(f, presentation);
                ApplyFacts(mirror);
                Assert.That(mirror.Visible.ActiveContextID, Is.EqualTo(rootID));
                Assert.That(mirror.Visible.Contexts.ContainsKey(childID), Is.False);
                Assert.That(mirror.Visible.ActiveContext.Pending[0].QueueActionID, Is.EqualTo(rootAction));
                Assert.That(mirror.Visible.ActiveContext.PendingChildren.Single().RequestID, Is.EqualTo(waitingRequest));
            }
        }

        [Test]
        public void GrandchildRestoreRebuildsAllThreeContexts()
        {
            using var f = new SchedulerTestFixture(false);
            using var presentation = new World("Grandchild queue recovery");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(f.World, bridge);
            Connect(presentation, bridge);
            f.EM.AddComponentData(f.Battle, new PresentationStateRevision());
            f.World.GetOrCreateSystemManaged<PresentationSnapshotExportSystem>().Update();
            var snapshots = presentation.GetOrCreateSystemManaged<PresentationSnapshotImportSystem>();
            snapshots.Update();
            uint root = f.ContextID;
            uint rootAction = f.Plan(f.Mei, f.Enemy);
            f.Commit();
            ulong firstRequest = f.Apply(f.Control(ActionControlKind.ExtraAction, f.Harun));
            f.Phases.Update(f.World.Unmanaged);
            uint child = f.ContextID;
            f.Snapshot.Open();
            uint childAction = f.Plan(f.Harun, f.Enemy);
            f.Commit();
            ulong secondRequest = f.Apply(f.Control(ActionControlKind.ExtraTurn, f.Toma));
            f.Phases.Update(f.World.Unmanaged);
            uint grandchild = f.ContextID;
            Assert.That(grandchild, Is.Not.EqualTo(child));
            uint revision = f.Snapshot.Open();
            Assert.That(f.Snapshot.Snapshots.TryRevert(f.Player, revision), Is.True);
            presentation.GetOrCreateSystemManaged<PresentationStageReversionSystem>().Update();
            f.World.GetOrCreateSystemManaged<PresentationStateRecoverySystem>().Update();
            snapshots.Update();
            ImportFacts(f, presentation);
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            ApplyFacts(mirror);
            Assert.That(mirror.Visible.Contexts.Count, Is.EqualTo(3));
            Assert.That(mirror.Visible.ActiveContextID, Is.EqualTo(grandchild));
            Assert.That(mirror.Visible.Contexts[root].Pending[0].QueueActionID, Is.EqualTo(rootAction));
            Assert.That(mirror.Visible.Contexts[child].Pending[0].QueueActionID, Is.EqualTo(childAction));
            Assert.That(mirror.Visible.Contexts[root].PendingChildren.Single().RequestID, Is.EqualTo(firstRequest));
            Assert.That(mirror.Visible.Contexts[root].PendingChildren.Single().ChildContextID, Is.EqualTo(child));
            Assert.That(mirror.Visible.Contexts[child].PendingChildren.Single().RequestID, Is.EqualTo(secondRequest));
            Assert.That(mirror.Visible.Contexts[child].PendingChildren.Single().ChildContextID, Is.EqualTo(grandchild));
        }
    }
}
