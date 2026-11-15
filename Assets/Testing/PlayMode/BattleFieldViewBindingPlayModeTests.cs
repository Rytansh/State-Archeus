using System;
using System.Collections;
using System.Reflection;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Assets;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Systems.Presentation;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class BattleFieldViewBindingPlayModeTests
    {
        private const ulong BattleID = 74;
        private static readonly uint C1 = StableHash32.HashFromString("C1");
        private static readonly uint C2 = StableHash32.HashFromString("C2");

        private World world;
        private BattleFieldViewBindingSystem binding;
        private BattleAssetLoadSession assets;
        private CharacterPresenterFactory factory;
        private PresentationRegistry registry;
        private GameObject root;
        private BattleFieldSlotPresenter sideA;
        private BattleFieldSlotPresenter sideB;
        private BattleFieldSlotPresenter attackSlot;
        private EntityManager EM => world.EntityManager;

        private static void SetField(object obj, string name, object value)
        {
            FieldInfo field = obj.GetType()
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(obj, value);
        }

        private static BattleFieldSlotPresenter MakeSlot(
            GameObject parent,
            string name,
            BattleSide side,
            FieldPosition pos,
            Vector3 location
        )
        {
            var slotGO = new GameObject(name);
            slotGO.transform.SetParent(parent.transform);
            slotGO.transform.position = location;
            // Assign serialized data before creating the ECS binder.
            var slot = slotGO.AddComponent<BattleFieldSlotPresenter>();
            SetField(slot, "side", side);
            SetField(slot, "position", pos);
            var anchor = new GameObject("Anchor");
            anchor.transform.SetParent(slotGO.transform);
            anchor.transform.position = location;
            SetField(slot, "characterAnchor", anchor.transform);
            return slot;
        }

        private Entity AddCard(
            uint runtimeID,
            uint definitionID,
            BattleSide side,
            CardPresentationLocation position
        )
        {
            Entity entity = EM.CreateEntity();
            EM.AddComponentData(
                entity,
                new CardPresentationState
                {
                    RuntimeID = runtimeID,
                    DefinitionID = definitionID,
                    CardType = RuntimeCardType.Character,
                    Side = side,
                    Location = position,
                }
            );
            return entity;
        }

        private static IEnumerator Load(BattleAssetLoadSession session)
        {
            for (
                int frame = 0;
                frame < 600 && session.State == BattleAssetLoadState.Loading;
                frame++
            )
            {
                session.Poll();
                yield return null;
            }
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            root = new GameObject("Isolated battlefield binder test");
            sideA = MakeSlot(
                root,
                "A Lead",
                BattleSide.SideA,
                FieldPosition.Lead,
                new Vector3(-2, 0, 0)
            );
            sideB = MakeSlot(
                root,
                "B Lead",
                BattleSide.SideB,
                FieldPosition.Lead,
                new Vector3(2, 0, 0)
            );
            attackSlot = MakeSlot(
                root,
                "A Force 1",
                BattleSide.SideA,
                FieldPosition.AttackingForceSlot1,
                new Vector3(-1, 0, 1)
            );

            world = new World("Battle presentation binder test");
            binding = world.GetOrCreateSystemManaged<BattleFieldViewBindingSystem>();
            Entity b = EM.CreateEntity();
            EM.AddComponentData(b, new BattlePresentationState { BattleRuntimeID = BattleID });
            Entity revision = EM.CreateEntity();
            EM.AddComponentData(
                revision,
                new PresentationMirrorRevision
                {
                    BattleRuntimeID = BattleID,
                    Value = 1,
                    Status = PresentationMirrorSyncStatus.Synchronized,
                }
            );

            var lookup = Resources.Load<CharacterVisualLookup>("ArcheusBattleAssetTestLookup");
            Assert.That(lookup, Is.Not.Null, "Generate test fixtures first.");
            assets = new BattleAssetLoadSession(lookup);
            assets.BeginLoad(new[] { C1, C2 });
            yield return Load(assets);
            registry = new PresentationRegistry();
            factory = new CharacterPresenterFactory(assets, registry, root.transform);
            binding.Configure(factory, BattleID);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            binding?.ClearBinding();
            factory?.DestroyInstances();
            yield return null;
            assets?.Dispose();
            if (world != null && world.IsCreated)
                world.Dispose();
            UnityEngine.Object.Destroy(root);
            yield return null;
        }

        [UnityTest]
        public IEnumerator InitialLeadsSpawnOnceAndUnchangedOccupancyNeverResetsTransform()
        {
            AddCard(100, C1, BattleSide.SideA, CardPresentationLocation.Field(FieldPosition.Lead));
            AddCard(101, C2, BattleSide.SideB, CardPresentationLocation.Field(FieldPosition.Lead));
            binding.Update();
            Assert.That(binding.Error, Is.Null);
            Assert.That(binding.IsInitialFieldReady(BattleID), Is.True);
            Assert.That(sideA.OccupantRuntimeID, Is.EqualTo(100));
            Assert.That(sideB.OccupantRuntimeID, Is.EqualTo(101));
            Assert.That(
                sideA.Occupant.transform.position,
                Is.EqualTo(sideA.CharacterAnchor.position)
            );
            var original = sideA.Occupant;
            original.transform.position = new Vector3(-9, 2, 4); // temporary Timeline excursion
            binding.Update();
            Assert.That(sideA.Occupant, Is.SameAs(original));
            Assert.That(original.transform.position, Is.EqualTo(new Vector3(-9, 2, 4)));
            yield return null;
        }

        [UnityTest]
        public IEnumerator DeployRetreatAndRevertReuseSamePresenter()
        {
            AddCard(100, C1, BattleSide.SideA, CardPresentationLocation.Field(FieldPosition.Lead));
            AddCard(101, C2, BattleSide.SideB, CardPresentationLocation.Field(FieldPosition.Lead));
            Entity movable = AddCard(
                102,
                C1,
                BattleSide.SideA,
                CardPresentationLocation.Hand(HandPosition.Slot1)
            );
            binding.Update();
            Assert.That(factory.TryGetPresenter(102, out _), Is.False);

            var card = EM.GetComponentData<CardPresentationState>(movable);
            card.Location = CardPresentationLocation.Field(FieldPosition.AttackingForceSlot1);
            EM.SetComponentData(movable, card);
            binding.Update();
            var firstInstance = attackSlot.Occupant;
            Assert.That(firstInstance, Is.Not.Null);
            Assert.That(firstInstance.RuntimeID, Is.EqualTo(102));

            card.Location = CardPresentationLocation.Hand(HandPosition.Slot1);
            EM.SetComponentData(movable, card);
            binding.Update();
            Assert.That(attackSlot.Occupant, Is.Null);
            Assert.That(firstInstance.gameObject.activeSelf, Is.False);

            // An authoritative stage-reversion snapshot can assign the same runtime ID again.
            card.Location = CardPresentationLocation.Field(FieldPosition.AttackingForceSlot1);
            EM.SetComponentData(movable, card);
            binding.Update();
            Assert.That(attackSlot.Occupant, Is.SameAs(firstInstance));
            Assert.That(firstInstance.gameObject.activeSelf, Is.True);
            yield return null;
        }

        [UnityTest]
        public IEnumerator MissingSlotReportsErrorAndPreventsReadiness()
        {
            AddCard(100, C1, BattleSide.SideA, CardPresentationLocation.Field(FieldPosition.Lead));
            AddCard(101, C2, BattleSide.SideB, CardPresentationLocation.Field(FieldPosition.Lead));
            AddCard(
                102,
                C1,
                BattleSide.SideB,
                CardPresentationLocation.Field(FieldPosition.AttackingForceSlot1)
            );
            binding.Update();
            Assert.That(binding.IsInitialFieldReady(BattleID), Is.False);
            StringAssert.Contains("No BattleFieldSlotPresenter", binding.Error);
            yield return null;
        }

        [UnityTest]
        public IEnumerator DuplicateOccupantForOneSlotIsRejected()
        {
            AddCard(100, C1, BattleSide.SideA, CardPresentationLocation.Field(FieldPosition.Lead));
            AddCard(102, C2, BattleSide.SideA, CardPresentationLocation.Field(FieldPosition.Lead));
            AddCard(101, C2, BattleSide.SideB, CardPresentationLocation.Field(FieldPosition.Lead));
            binding.Update();
            StringAssert.Contains("Multiple characters claim", binding.Error);
            Assert.That(binding.IsInitialFieldReady(BattleID), Is.False);
            yield return null;
        }
    }
}
