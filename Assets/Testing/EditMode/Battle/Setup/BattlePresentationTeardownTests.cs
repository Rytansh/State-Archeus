using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation.State;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class BattlePresentationTeardownTests
    {
        private World world;
        private EntityManager EM => world.EntityManager;

        [SetUp] public void SetUp() => world = new World("Presentation teardown isolation");
        [TearDown] public void TearDown() => world.Dispose();

        [Test]
        public void ClearBattleFiltersQueuedTransportAndKeepsAnotherBattle()
        {
            var bridge = new BattlePresentationBridge();
            bridge.PublishBattleStateUpdate(10, 1, new BattlePresentationState { BattleRuntimeID = 10 });
            bridge.PublishBattleStateUpdate(20, 1, new BattlePresentationState { BattleRuntimeID = 20 });
            bridge.RequestStateRecovery(10);
            bridge.RequestStateRecovery(20);
            bridge.PublishStateSnapshot(new PresentationStateSnapshot
            {
                Battle = new BattlePresentationState { BattleRuntimeID = 10 }
            });

            bridge.ClearBattle(10);
            Assert.That(bridge.PendingStateUpdateCount, Is.EqualTo(1));
            Assert.That(bridge.TryConsumeStateUpdate(out var update), Is.True);
            Assert.That(update.BattleRuntimeID, Is.EqualTo(20));
            Assert.That(bridge.TryTakeLatestStateSnapshot(out _), Is.False);
            Assert.That(bridge.TryTakeStateRecoveryRequest(out ulong recovery), Is.True);
            Assert.That(recovery, Is.EqualTo(20));
            Assert.That(bridge.TryTakeStateRecoveryRequest(out _), Is.False);

            // A terminated battle can be reused without stale recovery deduplication.
            bridge.RequestStateRecovery(10);
            Assert.That(bridge.TryTakeStateRecoveryRequest(out recovery), Is.True);
            Assert.That(recovery, Is.EqualTo(10));
        }

        [Test]
        public void ClearPresentationRemovesOnlyMatchingCurrentMirror()
        {
            var bridge = new BattlePresentationBridge();
            Entity current = EM.CreateEntity();
            EM.AddComponentData(current, new BattlePresentationState { BattleRuntimeID = 10 });
            Entity revision = EM.CreateEntity();
            EM.AddComponentData(revision, new PresentationMirrorRevision { BattleRuntimeID = 10, Value = 6 });
            Entity card = EM.CreateEntity();
            EM.AddComponentData(card, new CardPresentationState { RuntimeID = 102 });
            Entity player = EM.CreateEntity();
            EM.AddComponentData(player, new PlayerPresentationState());
            Entity character = EM.CreateEntity();
            EM.AddComponentData(character, new CharacterPresentationState { RuntimeID = 102 });
            Entity hand = EM.CreateEntity();
            EM.AddComponentData(hand, new HandPresentationState());
            Entity unrelated = EM.CreateEntity();
            Entity packet = EM.CreateEntity();
            EM.AddComponentData(packet, new PresentationActionPacket { BattleRuntimeID = 10 });
            Entity otherPacket = EM.CreateEntity();
            EM.AddComponentData(otherPacket, new PresentationActionPacket { BattleRuntimeID = 20 });

            BattleTeardownService.ClearPresentation(world, 10, bridge);
            foreach (Entity e in new[] { current, revision, card, player, character, hand, packet })
                Assert.That(EM.Exists(e), Is.False, $"Leaked mirror entity {e}");
            Assert.That(EM.Exists(unrelated), Is.True);
            Assert.That(EM.Exists(otherPacket), Is.True);
            Assert.DoesNotThrow(() => BattleTeardownService.ClearPresentation(world, 10, bridge));
        }

        [Test]
        public void ClearPresentationOfUnrelatedBattleDoesNotTouchCurrentMirror()
        {
            Entity current = EM.CreateEntity();
            EM.AddComponentData(current, new BattlePresentationState { BattleRuntimeID = 20 });
            Entity card = EM.CreateEntity();
            EM.AddComponentData(card, new CardPresentationState { RuntimeID = 1 });
            BattleTeardownService.ClearPresentation(world, 10, new BattlePresentationBridge());
            Assert.That(EM.Exists(current), Is.True);
            Assert.That(EM.Exists(card), Is.True);
        }

        [Test]
        public void ClearPresentationWithoutWorldStillClearsBridgeTransport()
        {
            var bridge = new BattlePresentationBridge();
            bridge.RequestStateRecovery(10);
            Assert.DoesNotThrow(() => BattleTeardownService.ClearPresentation(null, 10, bridge));
            Assert.That(bridge.PendingStateRecoveryRequestCount, Is.Zero);
        }
    }
}
