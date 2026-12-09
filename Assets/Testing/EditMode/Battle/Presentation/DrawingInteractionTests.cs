using Archeus.Battle.Buffers.Input;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Components.Turns;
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
    public sealed class DrawingInteractionTests
    {
        private static BattleSide Other(BattleSide side) =>
            side == BattleSide.SideA ? BattleSide.SideB : BattleSide.SideA;

        private static BattleSelection Selection(
            BattleSide side,
            BattleSelectionKind kind,
            uint id = 123
        ) => new BattleSelection(kind, id, 1, side, RuntimeCardType.Character);

        private static CardPresentationState Card(
            BattleSide side,
            CardPresentationLocation location
        ) =>
            new CardPresentationState
            {
                RuntimeID = 123,
                DefinitionID = 1,
                Side = side,
                CardType = RuntimeCardType.Character,
                Location = location,
            };

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void OnlyActivePlayersOwnHandCharacterCanBePlaced(BattleSide side)
        {
            var selection = Selection(side, BattleSelectionKind.HandCard);
            var card = Card(side, CardPresentationLocation.Hand(default));
            Assert.That(DrawingInteractionRules.CanPlace(selection, card, side), Is.True);
            Assert.That(DrawingInteractionRules.CanPlace(selection, card, Other(side)), Is.False);
            Assert.That(
                DrawingInteractionRules.CanPlace(
                    Selection(Other(side), BattleSelectionKind.HandCard),
                    card,
                    side
                ),
                Is.False
            );
            Assert.That(
                DrawingInteractionRules.CanPlace(
                    Selection(side, BattleSelectionKind.HandCard, 456),
                    card,
                    side
                ),
                Is.False
            );
            card.Side = Other(side);
            Assert.That(DrawingInteractionRules.CanPlace(selection, card, side), Is.False);
            card.Side = side;
            card.Location = CardPresentationLocation.Deck();
            Assert.That(DrawingInteractionRules.CanPlace(selection, card, side), Is.False);
            card.Location = CardPresentationLocation.Field(FieldPosition.AttackingForceSlot1);
            Assert.That(DrawingInteractionRules.CanPlace(selection, card, side), Is.False);
        }

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void OnlyActivePlayersAttackingForceCharactersCanRetreat(BattleSide side)
        {
            var selection = Selection(side, BattleSelectionKind.FieldCharacter);
            var card = Card(
                side,
                CardPresentationLocation.Field(FieldPosition.AttackingForceSlot1)
            );
            Assert.That(DrawingInteractionRules.CanRetreat(selection, card, side), Is.True);
            Assert.That(DrawingInteractionRules.CanRetreat(selection, card, Other(side)), Is.False);
            card.Side = Other(side);
            Assert.That(DrawingInteractionRules.CanRetreat(selection, card, side), Is.False);
            card.Side = side;
            card.Location = CardPresentationLocation.Field(FieldPosition.Lead);
            Assert.That(DrawingInteractionRules.CanRetreat(selection, card, side), Is.False);
            card.Location = CardPresentationLocation.Hand(default);
            Assert.That(DrawingInteractionRules.CanRetreat(selection, card, side), Is.False);
        }

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void OnlyUnoccupiedOwnAttackingForceSlotsAreEligible(BattleSide side)
        {
            foreach (
                var position in new[]
                {
                    FieldPosition.AttackingForceSlot1,
                    FieldPosition.AttackingForceSlot2,
                    FieldPosition.AttackingForceSlot3,
                }
            )
            {
                Assert.That(
                    DrawingInteractionRules.CanUseSlot(side, side, position, false),
                    Is.True
                );
                Assert.That(
                    DrawingInteractionRules.CanUseSlot(side, Other(side), position, false),
                    Is.False
                );
                Assert.That(
                    DrawingInteractionRules.CanUseSlot(side, side, position, true),
                    Is.False
                );
            }
            Assert.That(
                DrawingInteractionRules.CanUseSlot(side, side, FieldPosition.Lead, false),
                Is.False
            );
        }

        private static BattleVisibleState DrawingWindow() =>
            new BattleVisibleState
            {
                State = new BattlePresentationState
                {
                    BattleRuntimeID = 42,
                    TurnNumber = 1,
                    ActiveSide = BattleSide.SideA,
                    Phase = BattlePhase.Drawing,
                },
                ActiveContextID = 1,
                PhaseEpoch = 2,
            };

        [Test]
        public void PlacementWindowRejectsEveryContextBoundary()
        {
            var start = DrawingWindow();
            var current = start;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.True);
            current.State.ActiveSide = BattleSide.SideB;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.False);
            current = start;
            current.ActiveContextID++;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.False);
            current = start;
            current.PhaseEpoch++;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.False);
            current = start;
            current.State.TurnNumber++;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.False);
            current = start;
            current.State.BattleRuntimeID++;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.False);
            current = start;
            current.State.Phase = BattlePhase.Planning;
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(start, current), Is.False);
            Assert.That(DrawingInteractionRules.IsSameDrawingWindow(default, default), Is.False);
        }

        [Test]
        public void SideBExtraTurnDrawDeployAndRetreatThroughRealGateway()
        {
            using var f = new SchedulerTestFixture(false);
            var em = f.EM;
            Entity cardA = f.Snapshot.CreateCard(300);
            Entity cardB = f.Snapshot.CreateCard(301);
            em.SetComponentData(cardB, new CardOwner { Player = f.Opponent });
            em.GetBuffer<DeckCard>(f.Player).Add(new DeckCard { Card = cardA });
            em.GetBuffer<DeckCard>(f.Opponent).Add(new DeckCard { Card = cardB });

            // Reuse the real cross-side context activation path.
            f.Plan(f.Mei, f.Enemy);
            f.Commit();
            Entity parent = f.Context;
            f.Apply(f.Control(ActionControlKind.ExtraTurn, f.Enemy));
            f.Phases.Update(f.World.Unmanaged);
            f.Snapshot.Snapshots.Update();
            Assert.That(f.Context, Is.Not.EqualTo(parent));
            Assert.That(
                em.GetComponentData<ActiveTurnPlayer>(f.Battle).Player,
                Is.EqualTo(f.Opponent)
            );
            Assert.That(
                em.GetComponentData<BattleState>(f.Battle).Phase,
                Is.EqualTo(BattlePhase.Drawing)
            );

            Entity inbox = em.CreateEntity(typeof(BattleInputInboxTag));
            em.AddBuffer<BattleInputCommand>(inbox);
            var gateway = new BattleInputGateway(em, inbox);
            var route = f.World.CreateSystem<BattleInputRoutingSystem>();
            const ulong battleID = 42;
            void Process()
            {
                route.Update(f.World.Unmanaged);
                f.Drawing.Update(f.World.Unmanaged);
            }

            gateway.RequestDrawCards(battleID, BattleSide.SideA);
            Process();
            Assert.That(em.GetBuffer<HandCard>(f.Player).Length, Is.Zero);
            Assert.That(em.GetBuffer<DeckCard>(f.Player).Length, Is.EqualTo(1));

            gateway.RequestDrawCards(battleID, BattleSide.SideB);
            Process();
            Assert.That(em.GetBuffer<HandCard>(f.Opponent).Length, Is.EqualTo(1));
            Assert.That(em.GetBuffer<HandCard>(f.Opponent)[0].Card, Is.EqualTo(cardB));
            Assert.That(em.GetBuffer<DeckCard>(f.Opponent).Length, Is.Zero);
            Assert.That(
                em.GetComponentData<RemainingActionPoints>(f.Opponent).Value,
                Is.EqualTo(4)
            );

            gateway.RequestPlaceCard(
                battleID,
                BattleSide.SideB,
                301,
                FieldPosition.AttackingForceSlot1
            );
            Process();
            Assert.That(em.GetBuffer<HandCard>(f.Opponent).Length, Is.Zero);
            var field = em.GetBuffer<BattleParticipant>(f.Opponent);
            bool deployed = false;
            foreach (var entry in field)
                if (entry.Card == cardB && entry.Position == FieldPosition.AttackingForceSlot1)
                    deployed = true;
            Assert.That(deployed, Is.True);
            Assert.That(
                em.GetComponentData<RemainingActionPoints>(f.Opponent).Value,
                Is.EqualTo(3)
            );

            gateway.RequestRetreatCard(battleID, BattleSide.SideB, 301);
            Process();
            Assert.That(em.GetBuffer<HandCard>(f.Opponent).Length, Is.EqualTo(1));
            Assert.That(em.GetBuffer<HandCard>(f.Opponent)[0].Card, Is.EqualTo(cardB));
            Assert.That(
                em.GetComponentData<RemainingActionPoints>(f.Opponent).Value,
                Is.EqualTo(2)
            );
            Assert.That(em.GetBuffer<HandCard>(f.Player).Length, Is.Zero);
            Assert.That(em.GetBuffer<DeckCard>(f.Player).Length, Is.EqualTo(1));
        }
    }
}
