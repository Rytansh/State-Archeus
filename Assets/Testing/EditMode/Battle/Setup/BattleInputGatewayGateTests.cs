using Archeus.Battle.Buffers.Input;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Scheduling;
using Archeus.Game.Input;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class BattleInputGatewayGateTests
    {
        private World world;
        private Entity inbox;
        private BattleInputGateway gateway;
        private EntityManager EM => world.EntityManager;
        private DynamicBuffer<BattleInputCommand> Commands => EM.GetBuffer<BattleInputCommand>(inbox);

        [SetUp]
        public void SetUp()
        {
            world = new World("Gateway gate tests");
            inbox = EM.CreateEntity();
            EM.AddBuffer<BattleInputCommand>(inbox);
            gateway = new BattleInputGateway(EM, inbox);
        }

        [TearDown]
        public void TearDown() => world.Dispose();

        private void AllCommands(ulong id)
        {
            gateway.RequestDrawCards(id, BattleSide.SideA);
            gateway.RequestPlaceCard(id, BattleSide.SideA, 100, FieldPosition.AttackingForceSlot1);
            gateway.RequestRetreatCard(id, BattleSide.SideA, 100);
            gateway.RequestEndDrawing(id, BattleSide.SideA);
            gateway.RequestEndPlanning(id, BattleSide.SideA);
            gateway.RequestRevertStage(id, BattleSide.SideA);
            gateway.RequestQueueAction(id, BattleSide.SideA, 100, 200);
            gateway.RequestRemoveAction(id, BattleSide.SideA, 1);
            gateway.RequestMoveAction(id, BattleSide.SideA, 1, 0);
            gateway.RequestSelectInterrupt(id, BattleSide.SideA, 1, 1);
            gateway.RequestDebugSchedulerControl(id, BattleSide.SideA,
                ActionControlKind.SkipStages, 100, 200);
        }

        [Test]
        public void BlockedBattleRejectsEveryInputType()
        {
            gateway.BlockBattle(17);
            AllCommands(17);
            Assert.That(Commands.Length, Is.Zero);
            Assert.That(gateway.IsBattleInputAllowed(17), Is.False);
        }

        [Test]
        public void BlockPurgesAlreadyQueuedCommandsButPreservesOtherBattles()
        {
            gateway.RequestDrawCards(17, BattleSide.SideA);
            gateway.RequestDrawCards(18, BattleSide.SideB);
            gateway.RequestEndDrawing(17, BattleSide.SideA);
            gateway.BlockBattle(17);
            Assert.That(Commands.Length, Is.EqualTo(1));
            Assert.That(Commands[0].BattleID, Is.EqualTo(18));
        }

        [Test]
        public void AllowRestoresInputAndBlockedCommandsDoNotConsumeSequences()
        {
            gateway.BlockBattle(17);
            AllCommands(17);
            gateway.RequestDrawCards(18, BattleSide.SideA);
            gateway.AllowBattle(17);
            gateway.RequestEndDrawing(17, BattleSide.SideB);
            Assert.That(Commands.Length, Is.EqualTo(2));
            Assert.That(Commands[0].Sequence, Is.EqualTo(1));
            Assert.That(Commands[1].Sequence, Is.EqualTo(2));
            Assert.That(Commands[1].Type, Is.EqualTo(BattleInputCommandType.EndDrawing));
        }

        [Test]
        public void DiscardDoesNotChangeGateAndRepeatedBlocksAreSafe()
        {
            gateway.BlockBattle(17);
            gateway.BlockBattle(17);
            gateway.DiscardPending(17);
            Assert.That(gateway.IsBattleInputAllowed(17), Is.False);
            gateway.AllowBattle(17);
            gateway.AllowBattle(17);
            Assert.That(gateway.IsBattleInputAllowed(17), Is.True);
        }

        [Test]
        public void UngatedBattleRemainsUsableForHeadlessAndExistingTests()
        {
            AllCommands(42);
            Assert.That(Commands.Length, Is.EqualTo(11));
        }

        [Test]
        public void DiscardAndBlockRemainSafeAfterInboxDestruction()
        {
            EM.DestroyEntity(inbox);
            Assert.DoesNotThrow(() => gateway.BlockBattle(17));
            Assert.DoesNotThrow(() => gateway.DiscardPending(17));
            Assert.That(gateway.IsBattleInputAllowed(17), Is.False);
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        [Test]
        public void DebugAuthorityCannotBeGrantedWhileBattleIsBlocked()
        {
            Entity battle = EM.CreateEntity();
            EM.AddComponentData(battle, new Archeus.Battle.Components.Core.BattleID { Value = 17 });
            Entity player = EM.CreateEntity();
            EM.AddComponentData(player, new OwnedBattle { Battle = battle });
            EM.AddComponentData(player, new BattleSideAssignment { Side = BattleSide.SideA });
            EM.AddComponentData(player, new BattlePlayerIdentity { PlayerID = 123 });
            gateway.BlockBattle(17);
            gateway.EnableSchedulerDebug(17, BattleSide.SideA);
            Assert.That(EM.HasComponent<Archeus.Battle.Input.SchedulerDebugAuthority>(player), Is.False);
            gateway.AllowBattle(17);
            gateway.EnableSchedulerDebug(17, BattleSide.SideA);
            Assert.That(EM.HasComponent<Archeus.Battle.Input.SchedulerDebugAuthority>(player), Is.True);
        }
#endif
    }
}
