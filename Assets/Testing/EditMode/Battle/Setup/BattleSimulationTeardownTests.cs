using Archeus.Battle.Buffers.Input;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Requests;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Snapshots;
using Archeus.Game.BattleLoading;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class BattleSimulationTeardownTests
    {
        private World world;
        private EntityManager EM => world.EntityManager;

        [SetUp] public void SetUp() => world = new World("Battle teardown isolation");
        [TearDown] public void TearDown() => world.Dispose();

        private Entity Battle(ulong id)
        {
            Entity e = EM.CreateEntity(typeof(BattleTag));
            EM.AddComponentData(e, new BattleID { Value = id });
            return e;
        }

        private Entity Owned(Entity battle)
        {
            Entity e = EM.CreateEntity();
            EM.AddComponentData(e, new OwnedBattle { Battle = battle });
            return e;
        }

        [Test]
        public void TeardownRemovesOnlyTargetBattleAndItsDependents()
        {
            Entity first = Battle(77);
            Entity other = Battle(88);
            Entity firstPlayer = Owned(first);
            Entity firstCard = Owned(first);
            Entity firstContext = Owned(first);
            Entity otherPlayer = Owned(other);
            Entity staged = EM.CreateEntity();
            EM.AddBuffer<BattlePlayerEntry>(staged);
            Entity unrelated = EM.CreateEntity();

            Entity fenced = EM.CreateEntity();
            EM.AddComponentData(fenced, new StageCommandOwner { Battle = first, Revision = 4 });
            Entity roster = EM.CreateEntity();
            EM.AddComponentData(roster, new RosterReadyRequest { Battle = first });
            Entity drawing = EM.CreateEntity();
            EM.AddComponentData(drawing, new DrawCardsRequest { Player = firstPlayer });
            Entity revert = EM.CreateEntity();
            EM.AddComponentData(revert, new RevertStageRequest { Player = firstPlayer });

            Entity inbox = EM.CreateEntity();
            var commands = EM.AddBuffer<BattleInputCommand>(inbox);
            commands.Add(new BattleInputCommand { BattleID = 77 });
            commands.Add(new BattleInputCommand { BattleID = 88 });

            BattleTeardownService.ClearSimulation(world, 77, staged);

            foreach (Entity e in new[] { first, firstPlayer, firstCard, firstContext,
                staged, fenced, roster, drawing, revert })
                Assert.That(EM.Exists(e), Is.False, $"Leaked entity {e}");

            Assert.That(EM.Exists(other), Is.True);
            Assert.That(EM.Exists(otherPlayer), Is.True);
            Assert.That(EM.Exists(unrelated), Is.True);
            Assert.That(EM.Exists(inbox), Is.True);
            Assert.That(EM.GetBuffer<BattleInputCommand>(inbox).Length, Is.EqualTo(1));
            Assert.That(EM.GetBuffer<BattleInputCommand>(inbox)[0].BattleID, Is.EqualTo(88));
        }

        [Test]
        public void TeardownWithoutCreatedBattleDestroysOnlyStagedLoadout()
        {
            Entity staged = EM.CreateEntity();
            EM.AddBuffer<PlayerDeckEntry>(staged);
            Entity unrelated = EM.CreateEntity();
            BattleTeardownService.ClearSimulation(world, 77, staged);
            Assert.That(EM.Exists(staged), Is.False);
            Assert.That(EM.Exists(unrelated), Is.True);
        }

        [Test]
        public void RepeatedTeardownIsIdempotent()
        {
            Entity first = Battle(77);
            Entity child = Owned(first);
            BattleTeardownService.ClearSimulation(world, 77);
            Assert.DoesNotThrow(() => BattleTeardownService.ClearSimulation(world, 77));
            Assert.That(EM.Exists(first), Is.False);
            Assert.That(EM.Exists(child), Is.False);
        }
    }
}
