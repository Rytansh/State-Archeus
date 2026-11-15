using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Archeus.Battle.Buffers.Input;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Components.Requests;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Assets;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Systems.Presentation;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class BattleLaunchCoordinatorPlayModeTests
    {
        private const ulong ID = 750;
        private World simulation;
        private World presentation;
        private BattleInputGateway gateway;
        private BattleFieldViewBindingSystem binder;
        private BattleLaunchCoordinator coordinator;
        private GameObject root;
        private CanvasGroup cover;
        private Entity staged;
        private EntityManager Sim => simulation.EntityManager;
        private EntityManager Pres => presentation.EntityManager;

        private static void Set(object obj, string name, object value)
        {
            var field = obj.GetType()
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(obj, value);
        }

        private static void Slot(GameObject parent, string name, BattleSide side, Vector3 point)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(parent.transform);
            obj.transform.position = point;
            var slot = obj.AddComponent<BattleFieldSlotPresenter>();
            Set(slot, "side", side);
            Set(slot, "position", FieldPosition.Lead);
            Set(slot, "characterAnchor", obj.transform);
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            simulation = new World("Launch integration simulation stub");
            presentation = new World("Launch integration presentation mirror");
            binder = presentation.GetOrCreateSystemManaged<BattleFieldViewBindingSystem>();
            var registry = new PresentationRegistry();
            Entity reg = Pres.CreateEntity();
            Pres.AddComponentObject(reg, new PresentationRegistryReference { Registry = registry });

            Entity inbox = Sim.CreateEntity();
            Sim.AddBuffer<BattleInputCommand>(inbox);
            gateway = new BattleInputGateway(Sim, inbox);

            root = new GameObject("Battle launch integration objects");
            Slot(root, "A Lead", BattleSide.SideA, new Vector3(-2, 0, 0));
            Slot(root, "B Lead", BattleSide.SideB, new Vector3(2, 0, 0));

            GameObject overlay = new GameObject("Loading cover");
            overlay.transform.SetParent(root.transform);
            cover = overlay.AddComponent<CanvasGroup>();
            coordinator = root.AddComponent<BattleLaunchCoordinator>();
            Set(
                coordinator,
                "characterVisuals",
                Resources.Load<CharacterVisualLookup>("ArcheusBattleAssetTestLookup")
            );
            Assert.That(
                Resources.Load<CharacterVisualLookup>("ArcheusBattleAssetTestLookup"),
                Is.Not.Null
            );
            Set(coordinator, "loadingCover", cover);

            staged = StagedLoadout();
            yield return null;
        }

        private Entity StagedLoadout()
        {
            Entity request = Sim.CreateEntity();
            var players = Sim.AddBuffer<BattlePlayerEntry>(request);
            players.Add(
                new BattlePlayerEntry
                {
                    PlayerID = 1,
                    LeadCharacterDefinitionID = StableHash32.HashFromString("C1"),
                }
            );
            players.Add(
                new BattlePlayerEntry
                {
                    PlayerID = 2,
                    LeadCharacterDefinitionID = StableHash32.HashFromString("C2"),
                }
            );
            var deck = Sim.AddBuffer<PlayerDeckEntry>(request);
            deck.Add(
                new PlayerDeckEntry
                {
                    PlayerID = 1,
                    CardDefinitionID = StableHash32.HashFromString("C1"),
                    CardType = RuntimeCardType.Character,
                }
            );
            return request;
        }

        private static StartBattleRequest Request() =>
            new StartBattleRequest
            {
                BattleID = ID,
                BattleSeed = 12345,
                BattleConfigID = 0,
            };

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (coordinator != null)
                coordinator.EndBattle();
            if (root != null)
                Object.Destroy(root);
            yield return null;
            if (simulation != null && simulation.IsCreated)
                simulation.Dispose();
            if (presentation != null && presentation.IsCreated)
                presentation.Dispose();
        }

        [UnityTest]
        public IEnumerator CancelDuringLoadingPurgesLoadoutAndKeepsInputLocked()
        {
            Assert.That(coordinator.Begin(simulation, staged, Request(), gateway), Is.True);
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
            gateway.RequestDrawCards(ID, BattleSide.SideA);
            coordinator.EndBattle();
            Assert.That(coordinator.Stage, Is.EqualTo(BattleLaunchStage.Idle));
            Assert.That(Sim.Exists(staged), Is.False);
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
            Assert.That(coordinator.CanAcceptGameplayInput, Is.False);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ReadyPresentationOpensGateAndTeardownRemovesBothWorldsState()
        {
            var context = new WorldContext();
            var bridge = new BattlePresentationBridge();
            context.Register(new BattlePresentationWorld(presentation));
            context.Register(bridge);

            Assert.That(
                coordinator.Begin(simulation, staged, Request(), gateway, context),
                Is.True
            );
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
            // Real Addressables loading drives the coordinator until it submits the ECS request.
            for (
                int frame = 0;
                frame < 600 && !Sim.HasComponent<StartBattleRequest>(staged);
                frame++
            )
                yield return null;
            Assert.That(
                Sim.HasComponent<StartBattleRequest>(staged),
                Is.True,
                "Coordinator never completed asset preload and submitted StartBattleRequest."
            );
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);

            // Simulate just the published results of the existing deterministic setup pipeline.
            // We are NOT faking Addressables, and are NOT claiming to test roster construction here.
            Entity battle = Sim.CreateEntity(typeof(BattleTag));
            Sim.AddComponentData(battle, new BattleID { Value = ID });
            Sim.AddComponentData(battle, new BattleState { Phase = BattlePhase.Drawing });
            Entity activePlayer = Sim.CreateEntity();
            Sim.AddComponentData(activePlayer, new OwnedBattle { Battle = battle });
            Sim.AddComponentData(battle, new ActiveTurnPlayer { Player = activePlayer });

            Entity mirror = Pres.CreateEntity();
            Pres.AddComponentData(mirror, new BattlePresentationState { BattleRuntimeID = ID });
            Entity revision = Pres.CreateEntity();
            Pres.AddComponentData(
                revision,
                new PresentationMirrorRevision
                {
                    BattleRuntimeID = ID,
                    Value = 1,
                    Status = PresentationMirrorSyncStatus.Synchronized,
                }
            );
            Entity ca = Pres.CreateEntity();
            Pres.AddComponentData(
                ca,
                new CardPresentationState
                {
                    RuntimeID = 100,
                    DefinitionID = StableHash32.HashFromString("C1"),
                    CardType = RuntimeCardType.Character,
                    Side = BattleSide.SideA,
                    Location = CardPresentationLocation.Field(FieldPosition.Lead),
                }
            );
            Entity cb = Pres.CreateEntity();
            Pres.AddComponentData(
                cb,
                new CardPresentationState
                {
                    RuntimeID = 101,
                    DefinitionID = StableHash32.HashFromString("C2"),
                    CardType = RuntimeCardType.Character,
                    Side = BattleSide.SideB,
                    Location = CardPresentationLocation.Field(FieldPosition.Lead),
                }
            );

            for (
                int frame = 0;
                frame < 120 && coordinator.Stage != BattleLaunchStage.Active;
                frame++
            )
            {
                binder.Update();
                yield return null;
            }
            Assert.That(coordinator.Stage, Is.EqualTo(BattleLaunchStage.Active), coordinator.Error);
            Assert.That(coordinator.CanAcceptGameplayInput, Is.True);
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.True);
            Assert.That(cover.gameObject.activeSelf, Is.False);
            gateway.RequestDrawCards(ID, BattleSide.SideA);
            Assert.That(Sim.GetBuffer<BattleInputCommand>(GetInbox()).Length, Is.EqualTo(1));

            coordinator.EndBattle();
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
            Assert.That(Sim.Exists(battle), Is.False);
            Assert.That(Sim.Exists(activePlayer), Is.False);
            Assert.That(Sim.Exists(staged), Is.False);
            Assert.That(Pres.Exists(mirror), Is.False);
            Assert.That(Pres.Exists(ca), Is.False);
            Assert.That(Pres.Exists(cb), Is.False);
            Assert.That(Sim.GetBuffer<BattleInputCommand>(GetInbox()).Length, Is.Zero);
            Assert.That(coordinator.Stage, Is.EqualTo(BattleLaunchStage.Idle));
            yield return null;
        }

        [UnityTest]
        public IEnumerator MissingPresentationBootstrapTimesOutAndTearsDownStagedRequest()
        {
            Set(coordinator, "startupTimeoutSeconds", 0.05f);
            // Intentionally incomplete context; asset preload can succeed, but no
            // BattlePresentationWorld is available to launch a graphical battle.
            Assert.That(
                coordinator.Begin(simulation, staged, Request(), gateway, new WorldContext()),
                Is.True
            );
            LogAssert.Expect(
                LogType.Error,
                new Regex(
                    @"\[BattleLaunch\] Startup timeout while (LoadingAssets|WaitingForSimulation)\."
                )
            );
            for (
                int frame = 0;
                frame < 120 && coordinator.Stage != BattleLaunchStage.Failed;
                frame++
            )
                yield return null;
            Assert.That(coordinator.Stage, Is.EqualTo(BattleLaunchStage.Failed));
            Assert.That(Sim.Exists(staged), Is.False);
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
        }

        [UnityTest]
        public IEnumerator EndBattleAllowsANewLaunchWithoutReusingOldLoadout()
        {
            Assert.That(coordinator.Begin(simulation, staged, Request(), gateway), Is.True);
            coordinator.EndBattle();
            Assert.That(coordinator.Stage, Is.EqualTo(BattleLaunchStage.Idle));
            Entity second = StagedLoadout();
            Assert.That(coordinator.Begin(simulation, second, Request(), gateway), Is.True);
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
            Assert.That(Sim.Exists(second), Is.True);
            coordinator.EndBattle();
            Assert.That(Sim.Exists(second), Is.False);
            yield return null;
        }

        [UnityTest]
        public IEnumerator DestroyingCoordinatorDuringLoadingAlsoTearsDownOwnedLoadout()
        {
            Assert.That(coordinator.Begin(simulation, staged, Request(), gateway), Is.True);
            Object.Destroy(root);
            yield return null;
            Assert.That(Sim.Exists(staged), Is.False);
            Assert.That(gateway.IsBattleInputAllowed(ID), Is.False);
        }

        private Entity GetInbox()
        {
            using var query = Sim.CreateEntityQuery(ComponentType.ReadOnly<BattleInputCommand>());
            return query.GetSingletonEntity();
        }
    }
}
