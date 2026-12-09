using System.Linq;
using Archeus.Battle.Buffers.Input;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation.Input;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Systems.Input;
using Archeus.Game.Input;
using Archeus.Testing.Battle.Scheduling;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Presentation
{
    public sealed class PlanningInteractionTests
    {
        private static BattleSide Other(BattleSide side) =>
            side == BattleSide.SideA ? BattleSide.SideB : BattleSide.SideA;

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void OnlyOwnFieldCharacterCanInitiatePlanning(BattleSide side)
        {
            var selection = new BattleSelection(
                BattleSelectionKind.FieldCharacter,
                100,
                1,
                side,
                RuntimeCardType.Character
            );
            var card = new CardPresentationState
            {
                RuntimeID = 100,
                DefinitionID = 1,
                Side = side,
                CardType = RuntimeCardType.Character,
                Location = CardPresentationLocation.Field(FieldPosition.Lead),
            };
            Assert.That(PlanningInteractionRules.CanPlanSource(selection, card, side), Is.True);
            Assert.That(
                PlanningInteractionRules.CanPlanSource(selection, card, Other(side)),
                Is.False
            );
            card.Side = Other(side);
            Assert.That(PlanningInteractionRules.CanPlanSource(selection, card, side), Is.False);
            card.Side = side;
            card.RuntimeID = 101;
            Assert.That(PlanningInteractionRules.CanPlanSource(selection, card, side), Is.False);
            card.RuntimeID = 100;
            card.Location = CardPresentationLocation.Hand(default);
            Assert.That(PlanningInteractionRules.CanPlanSource(selection, card, side), Is.False);
            card.Location = CardPresentationLocation.Field(FieldPosition.Lead);
            Assert.That(PlanningInteractionRules.CanPlanSource(default, card, side), Is.False);
        }

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void TargetingAndRenderedQueueWindowCannotCrossSideOrContextBoundary(BattleSide side)
        {
            var start = PlanningInteractionRules.Window(
                new BattlePresentationState
                {
                    BattleRuntimeID = 42,
                    TurnNumber = 1,
                    Phase = BattlePhase.Planning,
                    ActiveSide = side,
                },
                new ActionOrderSnapshot
                {
                    BattleID = 42,
                    ActiveContextID = 1,
                    PhaseEpoch = 2,
                }
            );
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, start), Is.True);
            var current = start;
            current.State.ActiveSide = Other(side);
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, current), Is.False);
            current = start;
            current.ActiveContextID++;
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, current), Is.False);
            current = start;
            current.PhaseEpoch++;
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, current), Is.False);
            current = start;
            current.State.TurnNumber++;
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, current), Is.False);
            current = start;
            current.State.BattleRuntimeID++;
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, current), Is.False);
            current = start;
            current.State.Phase = BattlePhase.Attacking;
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(start, current), Is.False);
            Assert.That(PlanningInteractionRules.IsSamePlanningWindow(default, default), Is.False);
        }

        [Test]
        public void QueueEditsRequireRenderedSnapshotActiveContextAndManualAction()
        {
            var context = new ActionOrderContextView
            {
                ContextID = 1,
                Status = AttackingStageExecutionStatus.Active,
                Pending = new[]
                {
                    new ActionOrderItem
                    {
                        ContextID = 1,
                        QueueActionID = 10,
                        Origin = ActionOrigin.PlayerPlanned,
                    },
                    new ActionOrderItem
                    {
                        ContextID = 1,
                        QueueActionID = 11,
                        Origin = ActionOrigin.Passive,
                    },
                    new ActionOrderItem
                    {
                        ContextID = 1,
                        QueueActionID = 12,
                        Origin = ActionOrigin.PlayerPlanned,
                    },
                },
            };
            var order = new ActionOrderSnapshot
            {
                BattleID = 42,
                ActiveContextID = 1,
                Contexts = new[] { context },
            };
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(
                    order,
                    order,
                    context,
                    12,
                    out int index
                ),
                Is.True
            );
            Assert.That(index, Is.EqualTo(2));
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(order, order, context, 11, out _),
                Is.False
            );
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(order, order, context, 99, out _),
                Is.False
            );
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(
                    order,
                    new ActionOrderSnapshot(),
                    context,
                    10,
                    out _
                ),
                Is.False
            );
            context.Status = AttackingStageExecutionStatus.Suspended;
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(order, order, context, 10, out _),
                Is.False
            );
            context.Status = AttackingStageExecutionStatus.Active;
            order.ActiveContextID = 2;
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(order, order, context, 10, out _),
                Is.False
            );
            order.ActiveContextID = 1;
            order.Failure = SchedulerFailure.DispatchLimit;
            Assert.That(
                PlanningInteractionRules.TryResolveEditableIndex(order, order, context, 10, out _),
                Is.False
            );
        }

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void ActiveSideOffersAndGatewayQueueEditsAreSymmetric(BattleSide side)
        {
            using var f = new SchedulerTestFixture(false);
            var em = f.EM;
            Entity parent = Entity.Null;
            uint parentID = 0;
            Entity owner = f.Player;
            uint source = 100,
                second = 102,
                target = 200;
            if (side == BattleSide.SideB)
            {
                f.Actor(201, 10, f.Opponent);
                parentID = f.Plan(f.Mei, f.Enemy);
                f.Commit();
                parent = f.Context;
                f.Apply(f.Control(ActionControlKind.ExtraTurn, f.Enemy));
                f.Phases.Update(f.World.Unmanaged);
                f.Snapshot.Snapshots.Update();
                Assert.That(f.Context, Is.Not.EqualTo(parent));
                Assert.That(
                    em.GetComponentData<ActiveTurnPlayer>(f.Battle).Player,
                    Is.EqualTo(f.Opponent)
                );
                owner = f.Opponent;
                source = 200;
                second = 201;
                target = 100;
            }

            Entity inbox = em.CreateEntity(typeof(BattleInputInboxTag));
            em.AddBuffer<BattleInputCommand>(inbox);
            var gateway = new BattleInputGateway(em, inbox);
            var route = f.World.CreateSystem<BattleInputRoutingSystem>();
            void Process() => route.Update(f.World.Unmanaged);
            if (side == BattleSide.SideB)
            {
                gateway.RequestEndDrawing(42, side);
                Process();
                f.Drawing.Update(f.World.Unmanaged);
                f.Phases.Update(f.World.Unmanaged);
                f.Snapshot.Snapshots.Update();
            }
            Assert.That(
                em.GetComponentData<BattleState>(f.Battle).Phase,
                Is.EqualTo(BattlePhase.Planning)
            );
            var offers = f.Projection.Offers;
            var offer = offers.Single(x =>
                x.SourceRuntimeID == source && x.ActionType == CharacterActionType.NormalAttack
            );
            var secondOffer = offers.Single(x =>
                x.SourceRuntimeID == second && x.ActionType == CharacterActionType.NormalAttack
            );
            Assert.That(offer.Enabled && secondOffer.Enabled, Is.True);
            Assert.That(offer.AllowsTarget(target), Is.True);
            Assert.That(offer.AllowsTarget(second), Is.False);
            Assert.That(offers.Any(x => x.SourceRuntimeID == target), Is.False);

            gateway.RequestQueueAction(
                42,
                Other(side),
                source,
                target,
                offer.ActionType,
                offer.DefinitionID
            );
            gateway.RequestQueueAction(42, side, target, source);
            Process();
            Assert.That(em.GetBuffer<PlannedAction>(f.Context).Length, Is.Zero);
            int initialAP = em.GetComponentData<RemainingActionPoints>(owner).Value;
            gateway.RequestQueueAction(
                42,
                side,
                source,
                target,
                offer.ActionType,
                offer.DefinitionID
            );
            gateway.RequestQueueAction(
                42,
                side,
                second,
                target,
                secondOffer.ActionType,
                secondOffer.DefinitionID
            );
            Process();
            var pending = em.GetBuffer<PlannedAction>(f.Context);
            Assert.That(pending.Length, Is.EqualTo(2));
            Assert.That(pending[0].SubmittedByPlayer, Is.EqualTo(owner));
            Assert.That(pending[1].SubmittedByPlayer, Is.EqualTo(owner));
            uint firstID = pending[0].QueueActionID,
                secondID = pending[1].QueueActionID;
            Assert.That(
                em.GetComponentData<RemainingActionPoints>(owner).Value,
                Is.EqualTo(initialAP - 2)
            );
            gateway.RequestMoveAction(42, Other(side), secondID, 0);
            gateway.RequestRemoveAction(42, Other(side), firstID);
            Process();
            Assert.That(
                em.GetBuffer<PlannedAction>(f.Context)[0].QueueActionID,
                Is.EqualTo(firstID)
            );
            Assert.That(em.GetBuffer<PlannedAction>(f.Context).Length, Is.EqualTo(2));
            gateway.RequestMoveAction(42, side, secondID, 0);
            Process();
            Assert.That(
                em.GetBuffer<PlannedAction>(f.Context)[0].QueueActionID,
                Is.EqualTo(secondID)
            );
            gateway.RequestRemoveAction(42, side, firstID);
            Process();
            Assert.That(em.GetBuffer<PlannedAction>(f.Context).Length, Is.EqualTo(1));
            Assert.That(
                em.GetComponentData<RemainingActionPoints>(owner).Value,
                Is.EqualTo(initialAP - 1)
            );
            if (parent != Entity.Null)
            {
                Assert.That(em.GetBuffer<PlannedAction>(parent).Length, Is.EqualTo(1));
                Assert.That(
                    em.GetBuffer<PlannedAction>(parent)[0].QueueActionID,
                    Is.EqualTo(parentID)
                );
            }
        }
    }
}
