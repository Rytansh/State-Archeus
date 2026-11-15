using Archeus.Battle.Components.Requests;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Unity.Entities;
using UnityEngine;

public sealed class BattleTestHarness : MonoBehaviour
{
    [SerializeField]
    private BattleLaunchCoordinator coordinator;

    private void Start()
    {
        if (coordinator == null)
            coordinator = GetComponent<BattleLaunchCoordinator>();

        if (coordinator == null)
        {
            Debug.LogError("BattleTestHarness needs a BattleLaunchCoordinator.");
            return;
        }

        World world = BattleSimulationBootstrap.SimulationEcsWorld;

        if (world == null || !world.IsCreated)
        {
            Debug.LogError("Battle Simulation world has not been bootstrapped.");
            return;
        }

        EntityManager em = world.EntityManager;

        // Create the loadout, but DO NOT submit it yet.
        Entity loadout = em.CreateEntity();

        DynamicBuffer<BattlePlayerEntry> players = em.AddBuffer<BattlePlayerEntry>(loadout);

        players.Add(
            new BattlePlayerEntry
            {
                PlayerID = 1001,
                LeadCharacterDefinitionID = StableHash32.HashFromString("C1"),
            }
        );

        players.Add(
            new BattlePlayerEntry
            {
                PlayerID = 1002,
                LeadCharacterDefinitionID = StableHash32.HashFromString("C2"),
            }
        );

        DynamicBuffer<PlayerDeckEntry> deck = em.AddBuffer<PlayerDeckEntry>(loadout);

        deck.Add(
            new PlayerDeckEntry
            {
                PlayerID = 1001,
                CardDefinitionID = StableHash32.HashFromString("C1"),
                CardType = RuntimeCardType.Character,
            }
        );

        deck.Add(
            new PlayerDeckEntry
            {
                PlayerID = 1001,
                CardDefinitionID = StableHash32.HashFromString("C2"),
                CardType = RuntimeCardType.Character,
            }
        );

        deck.Add(
            new PlayerDeckEntry
            {
                PlayerID = 1002,
                CardDefinitionID = StableHash32.HashFromString("C1"),
                CardType = RuntimeCardType.Character,
            }
        );

        deck.Add(
            new PlayerDeckEntry
            {
                PlayerID = 1002,
                CardDefinitionID = StableHash32.HashFromString("C2"),
                CardType = RuntimeCardType.Character,
            }
        );

        deck.Add(
            new PlayerDeckEntry
            {
                PlayerID = 1002,
                CardDefinitionID = StableHash32.HashFromString("C1"),
                CardType = RuntimeCardType.Character,
            }
        );

        // The coordinator submits StartBattleRequest
        // only after the Addressable assets are ready.
        coordinator.Begin(
            world,
            loadout,
            new StartBattleRequest
            {
                BattleID = 1,
                BattleSeed = 12345678,
                BattleConfigID = 0,
            }
        );
    }
}
