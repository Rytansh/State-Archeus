using System.Collections.Generic;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Requests;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Runtime;
using Archeus.Battle.Snapshots;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Systems.Turnflow
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(DrawingStageGroup))]
    public partial struct DrawingStageSystem : ISystem
    {
        private EntityQuery requestQuery;

        public void OnCreate(ref SystemState state)
        {
            requestQuery = state.GetEntityQuery(
                ComponentType.ReadOnly<DrawingRequestOrder>(),
                ComponentType.ReadOnly<StageCommandOwner>()
            );
            state.RequireForUpdate(requestQuery);
        }

        public void OnUpdate(ref SystemState state)
        {
            EntityManager em = state.EntityManager;

            using NativeArray<Entity> requestEntities = requestQuery.ToEntityArray(Allocator.Temp);

            var ordered = new List<(uint Sequence, Entity Entity)>(requestEntities.Length);
            foreach (Entity entity in requestEntities)
            {
                uint sequence = em.GetComponentData<DrawingRequestOrder>(entity).NextRequestNumber;
                ordered.Add((sequence, entity));
            }

            ordered.Sort(
                (left, right) =>
                {
                    int comparison = left.Sequence.CompareTo(right.Sequence);
                    if (comparison != 0)
                        return comparison;

                    comparison = left.Entity.Index.CompareTo(right.Entity.Index);
                    return comparison != 0
                        ? comparison
                        : left.Entity.Version.CompareTo(right.Entity.Version);
                }
            );

            using var ecb = new EntityCommandBuffer(Allocator.Temp);
            foreach (var entry in ordered)
            {
                Entity requestEntity = entry.Entity;
                if (!em.Exists(requestEntity))
                    continue;

                StageCommandOwner owner = em.GetComponentData<StageCommandOwner>(requestEntity);

                if (em.Exists(owner.Battle) && em.HasComponent<StageSnapshotStatus>(owner.Battle))
                {
                    StageSnapshotStatus snapshot = em.GetComponentData<StageSnapshotStatus>(
                        owner.Battle
                    );

                    if (snapshot.IsValid && snapshot.Revision == owner.Revision)
                    {
                        if (em.HasComponent<DrawCardsRequest>(requestEntity))
                        {
                            ProcessDrawCardRequest(
                                ref state,
                                em.GetComponentData<DrawCardsRequest>(requestEntity)
                            );
                        }
                        else if (em.HasComponent<PlaceCardRequest>(requestEntity))
                        {
                            ProcessPlaceCardRequest(
                                ref state,
                                em.GetComponentData<PlaceCardRequest>(requestEntity)
                            );
                        }
                        else if (em.HasComponent<RetreatCardRequest>(requestEntity))
                        {
                            ProcessRetreatCardRequest(
                                ref state,
                                em.GetComponentData<RetreatCardRequest>(requestEntity)
                            );
                        }
                        else if (em.HasComponent<EndDrawingRequest>(requestEntity))
                        {
                            ProcessEndDrawingRequest(
                                ref state,
                                em.GetComponentData<EndDrawingRequest>(requestEntity)
                            );
                        }
                    }
                }

                ecb.DestroyEntity(requestEntity);
            }

            ecb.Playback(em);
        }

        private static bool TryGetDrawingBattle(
            ref SystemState state,
            Entity player,
            out Entity battle
        )
        {
            return TurnCommandValidator.TryGetActiveBattle(
                    ref state,
                    player,
                    BattlePhase.Drawing,
                    out battle
                ) && !state.EntityManager.HasComponent<BattleDrawingCompleteTag>(battle);
        }

        private void ProcessDrawCardRequest(ref SystemState state, in DrawCardsRequest request)
        {
            EntityManager em = state.EntityManager;
            Entity player = request.Player;

            if (
                !TryGetDrawingBattle(ref state, player, out Entity battle)
                || !em.HasComponent<MaxHandSize>(player)
                || !em.HasBuffer<DeckCard>(player)
                || !em.HasBuffer<HandCard>(player)
                || !em.HasComponent<BattleRNG>(battle)
            )
                return;

            BattleRNG rng = em.GetComponentData<BattleRNG>(battle);
            int maxHandSize = em.GetComponentData<MaxHandSize>(player).Value;
            DynamicBuffer<DeckCard> deck = em.GetBuffer<DeckCard>(player);
            DynamicBuffer<HandCard> hand = em.GetBuffer<HandCard>(player);

            while (hand.Length < maxHandSize && deck.Length > 0)
            {
                if (
                    !CardZoneResolver.TryDrawRandomCard(
                        ref rng,
                        ref deck,
                        ref hand,
                        maxHandSize,
                        out Entity drawnCard
                    )
                )
                    break;

                if (em.HasComponent<CardRuntimeID>(drawnCard))
                {
                    uint id = em.GetComponentData<CardRuntimeID>(drawnCard).Value;
                    Logging.Info(LogCategory.Combat, $"Card {id} drawn by player {player.Index}.");
                }
            }

            em.SetComponentData(battle, rng);
        }

        private void ProcessPlaceCardRequest(ref SystemState state, in PlaceCardRequest request)
        {
            EntityManager em = state.EntityManager;
            Entity player = request.Player;
            Entity card = request.CardToPlace;

            if (
                !TryGetDrawingBattle(ref state, player, out _)
                || !em.HasComponent<RemainingActionPoints>(player)
                || !em.HasBuffer<HandCard>(player)
                || !em.HasBuffer<BattleParticipant>(player)
            )
                return;

            if (card == Entity.Null || !em.Exists(card))
            {
                Logging.Warn(LogCategory.Combat, "Attempted to place an invalid card.");
                return;
            }

            RemainingActionPoints ap = em.GetComponentData<RemainingActionPoints>(player);
            if (ap.Value <= 0)
            {
                Logging.Warn(LogCategory.Combat, "Not enough AP to place card.");
                return;
            }

            if (em.HasComponent<RetreatedThisTurn>(card))
            {
                Logging.Warn(
                    LogCategory.Combat,
                    "This card was retreated during the current turn."
                );
                return;
            }

            DynamicBuffer<HandCard> hand = em.GetBuffer<HandCard>(player);
            DynamicBuffer<BattleParticipant> field = em.GetBuffer<BattleParticipant>(player);

            if (!CardZoneResolver.TryDeployCard(card, request.Position, ref hand, ref field))
            {
                Logging.Warn(LogCategory.Combat, "Card could not be deployed.");
                return;
            }

            ap.Value--;
            em.SetComponentData(player, ap);
            Logging.Info(LogCategory.Combat, $"Card {card.Index} deployed to {request.Position}.");
        }

        private void ProcessRetreatCardRequest(ref SystemState state, in RetreatCardRequest request)
        {
            EntityManager em = state.EntityManager;
            Entity player = request.Player;
            Entity card = request.CardToRetreat;

            if (
                !TryGetDrawingBattle(ref state, player, out _)
                || !em.HasComponent<RemainingActionPoints>(player)
                || !em.HasComponent<MaxHandSize>(player)
                || !em.HasBuffer<BattleParticipant>(player)
                || !em.HasBuffer<HandCard>(player)
            )
                return;

            if (card == Entity.Null || !em.Exists(card))
            {
                Logging.Warn(LogCategory.Combat, "Attempted to retreat an invalid card.");
                return;
            }

            if (
                em.HasComponent<LeadCharacter>(player)
                && em.GetComponentData<LeadCharacter>(player).Value == card
            )
            {
                Logging.Warn(LogCategory.Combat, "The lead character cannot retreat.");
                return;
            }

            if (em.HasComponent<CannotRetreatTag>(card))
            {
                Logging.Warn(LogCategory.Combat, "This card cannot retreat.");
                return;
            }

            if (em.HasComponent<RetreatedThisTurn>(card))
            {
                Logging.Warn(
                    LogCategory.Combat,
                    "This card has already retreated during the current turn."
                );
                return;
            }

            RemainingActionPoints ap = em.GetComponentData<RemainingActionPoints>(player);
            if (ap.Value <= 0)
            {
                Logging.Warn(LogCategory.Combat, "Not enough AP to retreat card.");
                return;
            }

            int maxHandSize = em.GetComponentData<MaxHandSize>(player).Value;
            DynamicBuffer<BattleParticipant> field = em.GetBuffer<BattleParticipant>(player);
            DynamicBuffer<HandCard> hand = em.GetBuffer<HandCard>(player);

            if (!CardZoneResolver.TryRetreatCard(card, ref field, ref hand, maxHandSize))
            {
                Logging.Warn(LogCategory.Combat, "Card could not be retreated.");
                return;
            }

            ap.Value--;
            em.SetComponentData(player, ap);

            em.AddComponent<RetreatedThisTurn>(card);

            Logging.Info(LogCategory.Combat, $"Card {card.Index} retreated.");
        }

        private void ProcessEndDrawingRequest(ref SystemState state, in EndDrawingRequest request)
        {
            EntityManager em = state.EntityManager;
            Entity player = request.Player;

            if (!TryGetDrawingBattle(ref state, player, out Entity battle))
                return;

            em.AddComponent<BattleDrawingCompleteTag>(battle);

            Logging.Info(LogCategory.Combat, $"Player {player.Index} completed the Drawing Stage.");
        }
    }
}
