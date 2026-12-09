using System.Linq;
using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Systems.Presentation;
using Archeus.Game.Bootstrap;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class ActionOrderPresentationTests
    {
        private static void Connect(World world, BattlePresentationBridge bridge)
        {
            Entity reference = world.EntityManager.CreateEntity();
            world.EntityManager.AddComponentObject(
                reference,
                new BattlePresentationBridgeReference { Bridge = bridge }
            );
        }

        private static void ImportFacts(SchedulerTestFixture f, World presentation)
        {
            f.World.GetOrCreateSystemManaged<PresentationFactExportSystem>().Update();
            presentation.GetOrCreateSystemManaged<PresentationFactImportSystem>().Update();
            presentation.GetOrCreateSystemManaged<ActionOrderFactImportSystem>().Update();
        }

        // Only tests consume facts directly. Runtime playback must use the presentation scheduler.
        private static void ApplyImportedFacts(ActionOrderMirror mirror)
        {
            while (mirror.PendingVisualTransitions.Count != 0)
            {
                var fact = mirror.PendingVisualTransitions.Peek();
                mirror.Visible.Apply(fact);
                mirror.PendingVisualTransitions.Dequeue();
            }
        }

        [Test]
        public void InitialIncrementalAndRecoveryExportsReconcileAuthoritativeOrder()
        {
            using var f = new SchedulerTestFixture(false);
            using var presentation = new World("Action order projection import");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(f.World, bridge);
            Connect(presentation, bridge);
            f.EM.AddComponentData(f.Battle, new PresentationStateRevision());
            f.Plan(f.Mei, f.Enemy);
            f.World.GetOrCreateSystemManaged<PresentationSnapshotExportSystem>().Update();
            var imports = presentation.GetOrCreateSystemManaged<PresentationSnapshotImportSystem>();
            imports.Update();
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            Assert.That(mirror.State.Contexts.Single().Pending.Length, Is.EqualTo(1));
            f.Apply(f.Control(ActionControlKind.Append, f.Harun));
            f.World.GetOrCreateSystemManaged<ActionOrderExportSystem>().Update();
            presentation.GetOrCreateSystemManaged<PresentationUpdateImportSystem>().Update();
            Assert.That(mirror.State.Contexts.Single().Pending.Length, Is.EqualTo(2));
            mirror.State = new ActionOrderSnapshot { BattleID = 42 };
            bridge.RequestStateRecovery(42);
            f.World.GetOrCreateSystemManaged<PresentationStateRecoverySystem>().Update();
            imports.Update();
            Assert.That(
                ActionOrderPublication.Fingerprint(mirror.State),
                Is.EqualTo(ActionOrderPublication.Fingerprint(f.Projection))
            );
        }

        [Test]
        public void IntermediateTransitionsAreNotLostAndSchedulerFactsNeverEnterAnimationPackets()
        {
            using var f = new SchedulerTestFixture();
            using var presentation = new World("Scheduler fact import");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(f.World, bridge);
            Connect(presentation, bridge);
            uint original = f.Plan(
                f.Toma,
                f.Enemy,
                Archeus.Battle.Data.Actions.CharacterActionType.SuperchargedAttack
            );
            f.Commit();
            f.RunAction();
            ImportFacts(f, presentation);
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            var transitions = mirror.Transitions.ToArray();
            int index = System.Array.FindIndex(
                transitions,
                x => x.Kind == SchedulerFactKind.Interrupted
            );
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            Assert.That(transitions[index + 1].Kind, Is.EqualTo(SchedulerFactKind.Inserted));
            Assert.That(transitions[index + 2].Kind, Is.EqualTo(SchedulerFactKind.AttemptSettled));

            var pendingFacts = mirror.PendingVisualTransitions.ToArray();
            Assert.That(pendingFacts, Is.Not.Empty);
            Assert.That(
                pendingFacts.All(fact => fact.FactType == PresentationFactType.SchedulerTransition),
                Is.True
            );
            var sequences = pendingFacts.Select(fact => fact.FactMetadata.Sequence).ToArray();
            Assert.That(sequences, Is.Ordered.Ascending);
            Assert.That(sequences.Distinct().Count(), Is.EqualTo(sequences.Length));
            Assert.That(mirror.Visible.Contexts.Count, Is.Zero);
            Assert.That(mirror.Visible.BattleID, Is.Zero, "Import must not advance visible state.");

            var assembly = presentation.CreateSystem<BattlePresentationAssemblySystem>();
            assembly.Update(presentation.Unmanaged);
            using var packets = presentation.EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<PresentationActionPacket>()
            );
            Assert.That(
                packets.CalculateEntityCount(),
                Is.Zero,
                "Interrupted attempt packets must be removed, never sealed as success."
            );
            Assert.That(
                f.EM.GetBuffer<PlannedAction>(f.Context).Length,
                Is.EqualTo(1),
                "UI import must not advance simulation."
            );

            // Consume the real exported facts to verify the historical projection contract.
            ApplyImportedFacts(mirror);
            var visible = mirror.Visible.ActiveContext;
            var authoritative = f.Projection.Contexts.Single(x => x.ContextID == f.ContextID);
            Assert.That(visible, Is.Not.Null);
            Assert.That(visible.Executing.HasValue, Is.False);
            Assert.That(visible.Pending.Count, Is.EqualTo(1));
            Assert.That(visible.Pending[0].QueueActionID, Is.Not.EqualTo(original));
            Assert.That(
                visible.Pending[0].QueueActionID,
                Is.EqualTo(authoritative.Pending[0].QueueActionID)
            );
            Assert.That(
                visible.Pending[0].DefinitionID,
                Is.EqualTo(authoritative.Pending[0].DefinitionID)
            );
            Assert.That(
                visible.Pending[0].TargetMode,
                Is.EqualTo(authoritative.Pending[0].TargetMode)
            );
            Assert.That(visible.Pending[0].Origin, Is.EqualTo(ActionOrigin.InterruptReplacement));
            Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.EqualTo(1));
        }

        [Test]
        public void PlanningReversionClearsAbandonedTransitionsAndRecoveryRestoresQueue()
        {
            using var f = new SchedulerTestFixture(false);
            using var presentation = new World("Reverted order mirror");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(f.World, bridge);
            Connect(presentation, bridge);
            f.EM.AddComponentData(f.Battle, new PresentationStateRevision());
            f.World.GetOrCreateSystemManaged<PresentationSnapshotExportSystem>().Update();
            var imports = presentation.GetOrCreateSystemManaged<PresentationSnapshotImportSystem>();
            imports.Update();
            uint revision = f.Snapshot.Open();
            f.Plan(f.Mei, f.Enemy);
            f.World.GetOrCreateSystemManaged<ActionOrderExportSystem>().Update();
            presentation.GetOrCreateSystemManaged<PresentationUpdateImportSystem>().Update();
            ImportFacts(f, presentation);
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            Assert.That(mirror.State.Contexts.Single().Pending.Length, Is.EqualTo(1));
            Assert.That(mirror.PendingVisualTransitions.Count, Is.GreaterThan(0));
            // Fixture can begin in Planning without emitting a root activation fact.
            // A planning transition still establishes the projection's battle and watermark.
            mirror.Visible.Apply(mirror.PendingVisualTransitions.Peek());
            mirror.PendingVisualTransitions.Dequeue();
            Assert.That(mirror.Visible.BattleID, Is.EqualTo(mirror.State.BattleID));
            Assert.That(mirror.Visible.LastSequence, Is.GreaterThan(0));
            // Ensure there is still an unconsumed transition to clear.
            f.Plan(f.Harun, f.Enemy);
            ImportFacts(f, presentation);
            Assert.That(mirror.PendingVisualTransitions.Count, Is.GreaterThan(0));
            Assert.That(f.Snapshot.Snapshots.TryRevert(f.Player, revision), Is.True);
            presentation.GetOrCreateSystemManaged<PresentationStageReversionSystem>().Update();
            Assert.That(mirror.State, Is.Null);
            Assert.That(mirror.Transitions.Count, Is.Zero);
            Assert.That(mirror.PendingVisualTransitions.Count, Is.Zero);
            Assert.That(mirror.Visible.Contexts.Count, Is.Zero);
            Assert.That(mirror.Visible.BattleID, Is.Zero);
            Assert.That(mirror.Visible.ActiveContextID, Is.Zero);
            Assert.That(mirror.Visible.LastSequence, Is.Zero);
            Assert.That(mirror.Visible.SchedulerFailed, Is.False);
            f.World.GetOrCreateSystemManaged<PresentationStateRecoverySystem>().Update();
            imports.Update();
            Assert.That(mirror.State.Contexts.Single().Pending.Length, Is.Zero);
        }

        [Test]
        public void ContextProjectionIncludesSuspendedParentBudgetAndActiveChildRestriction()
        {
            using var f = new SchedulerTestFixture(false);
            f.Plan(f.Mei, f.Enemy);
            f.Commit();
            Entity parent = f.Context;
            f.Apply(f.Control(ActionControlKind.ExtraAction, f.Harun));
            f.Phases.Update(f.World.Unmanaged);
            var state = f.Projection;
            Assert.That(state.Contexts.Length, Is.EqualTo(2));
            var parentView = state.Contexts.Single(x => x.ContextID != state.ActiveContextID);
            var child = state.Contexts.Single(x => x.ContextID == state.ActiveContextID);
            Assert.That(parentView.Status, Is.EqualTo(AttackingStageExecutionStatus.Suspended));
            Assert.That(parentView.RemainingAP, Is.EqualTo(3));
            Assert.That(parentView.Pending.Length, Is.EqualTo(1));
            Assert.That(child.ParentID, Is.EqualTo(parentView.ContextID));
            Assert.That(child.RestrictedActor, Is.EqualTo(102));
            Assert.That(child.RemainingAP, Is.EqualTo(1));
        }

        [Test]
        public void NewBattleSnapshotRetiresOldVisibleOrderAndPendingFacts()
        {
            using var first = new SchedulerTestFixture(false, battleID: 42);
            using var second = new SchedulerTestFixture(false, battleID: 43);
            using var presentation = new World("Replacement battle snapshot");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(first.World, bridge);
            Connect(second.World, bridge);
            Connect(presentation, bridge);
            first.EM.AddComponentData(first.Battle, new PresentationStateRevision());
            second.EM.AddComponentData(second.Battle, new PresentationStateRevision());
            first.Plan(first.Mei, first.Enemy);
            first.Commit();
            first.World.GetOrCreateSystemManaged<PresentationSnapshotExportSystem>().Update();
            var imports = presentation.GetOrCreateSystemManaged<PresentationSnapshotImportSystem>();
            imports.Update();
            ImportFacts(first, presentation);
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            ApplyImportedFacts(mirror);
            Assert.That(mirror.Visible.BattleID, Is.EqualTo(42));
            Assert.That(mirror.Visible.ActiveContext.Pending.Count, Is.EqualTo(1));
            first.Apply(first.Control(ActionControlKind.Append, first.Harun));
            ImportFacts(first, presentation);
            Assert.That(mirror.PendingVisualTransitions.Count, Is.GreaterThan(0));

            second.World.GetOrCreateSystemManaged<PresentationSnapshotExportSystem>().Update();
            imports.Update();
            Assert.That(mirror.State.BattleID, Is.EqualTo(43));
            Assert.That(mirror.Visible.BattleID, Is.Zero);
            Assert.That(mirror.Visible.Contexts, Is.Empty);
            Assert.That(mirror.PendingVisualTransitions, Is.Empty);
            Assert.That(mirror.Transitions, Is.Empty);
        }

        [TestCase(
            ActionControlKind.ExtraAction,
            AttackingStageExecutionType.ExtraAction,
            BattlePhase.Planning
        )]
        [TestCase(
            ActionControlKind.ExtraTurn,
            AttackingStageExecutionType.ExtraTurn,
            BattlePhase.Drawing
        )]
        public void RealContextRequestActivatesChildAndBlocksParentDispatch(
            ActionControlKind control,
            AttackingStageExecutionType type,
            BattlePhase inputPhase
        )
        {
            using var f = new SchedulerTestFixture(false);
            using var presentation = new World("Context request projection");
            _ = new BattlePresentationWorld(presentation);
            var bridge = new BattlePresentationBridge();
            Connect(f.World, bridge);
            Connect(presentation, bridge);
            uint actionID = f.Plan(f.Mei, f.Enemy);
            f.Commit();
            Entity parentEntity = f.Context;
            uint parentID = f.ContextID;
            ulong requestID = f.Apply(f.Control(control, f.Harun));

            // Pending child must block further parent action dispatch even before activation.
            f.RunAction();
            Assert.That(f.EM.GetBuffer<PlannedAction>(parentEntity).Length, Is.EqualTo(1));
            f.Phases.Update(f.World.Unmanaged);
            var state = f.Projection;
            Assert.That(state.ActiveContextID, Is.Not.EqualTo(parentID));
            Assert.That(f.EM.GetComponentData<BattleState>(f.Battle).Phase, Is.EqualTo(inputPhase));
            f.RunAction();
            Assert.That(f.EM.GetBuffer<PlannedAction>(parentEntity).Length, Is.EqualTo(1));
            Assert.That(f.Projection.HasExecuting, Is.False);

            ImportFacts(f, presentation);
            var mirror = ActionOrderMirrorAccess.Get(presentation.EntityManager);
            var facts = mirror
                .PendingVisualTransitions.Select(x => x.FactPayload.Scheduler)
                .ToArray();
            var queued = facts.Single(x => x.Kind == SchedulerFactKind.ContextTransitionQueued);
            var activated = facts.Single(x =>
                x.Kind == SchedulerFactKind.ContextActivated && x.ContextRequestID == requestID
            );
            Assert.That(queued.ContextRequestID, Is.EqualTo(requestID));
            Assert.That(queued.ParentContextID, Is.EqualTo(parentID));
            Assert.That(queued.ContextType, Is.EqualTo(type));
            Assert.That(activated.ContextID, Is.EqualTo(state.ActiveContextID));
            ApplyImportedFacts(mirror);
            var parent = mirror.Visible.Contexts[parentID];
            Assert.That(parent.Status, Is.EqualTo(AttackingStageExecutionStatus.Suspended));
            Assert.That(parent.Pending.Single().QueueActionID, Is.EqualTo(actionID));
            Assert.That(parent.PendingChildren.Single().RequestID, Is.EqualTo(requestID));
            Assert.That(
                parent.PendingChildren.Single().ChildContextID,
                Is.EqualTo(state.ActiveContextID)
            );
            Assert.That(mirror.Visible.ActiveContext.Type, Is.EqualTo(type));
            Assert.That(mirror.Visible.ActiveContext.HasQueueSeed, Is.False);
        }
    }
}
