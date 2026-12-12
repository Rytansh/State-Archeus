using Archeus.Battle.Components.Combat;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Runtime
{
    /// <summary>Stateless queries over player-owned participation. No cached membership.</summary>
    public static class BattlefieldQueries
    {
        public static bool Belongs(EntityManager em, Entity entity, Entity battle) =>
            em.Exists(entity) && em.HasComponent<OwnedBattle>(entity)
            && em.GetComponentData<OwnedBattle>(entity).Battle == battle;

        public static Entity ResolveCharacter(EntityManager entities, Entity battle, uint id)
        {
            if (id == 0)
                return Entity.Null;
            using var query = entities.CreateEntityQuery(ComponentType.ReadOnly<CharacterTag>(),
                ComponentType.ReadOnly<OwnedBattle>(), ComponentType.ReadOnly<CardRuntimeID>());
            using var cards = query.ToEntityArray(Allocator.Temp);
            foreach (var card in cards)
                if (entities.GetComponentData<OwnedBattle>(card).Battle == battle
                    && entities.GetComponentData<CardRuntimeID>(card).Value == id)
                    return card;
            return Entity.Null;
        }

        public static bool IsOnField(EntityManager em, Entity card, Entity player)
        {
            if (!em.Exists(player) || !em.HasBuffer<BattleParticipant>(player)) return false;
            foreach (var entry in em.GetBuffer<BattleParticipant>(player, true))
                if (entry.Card == card) return true;
            return false;
        }

        private static bool ValidPlayer(EntityManager em, Entity battle, Entity player) =>
            Belongs(em, player, battle) && em.HasComponent<PlayerTag>(player)
            && em.HasComponent<BattleSideAssignment>(player)
            && em.HasBuffer<BattleParticipant>(player)
            && (em.GetComponentData<BattleSideAssignment>(player).Side == BattleSide.SideA
                || em.GetComponentData<BattleSideAssignment>(player).Side == BattleSide.SideB);

        private static bool IsRegisteredPlayer(EntityManager em, Entity battle, Entity player)
        {
            if (!em.Exists(battle) || !em.HasBuffer<BattlePlayerReference>(battle)) return false;
            foreach (var reference in em.GetBuffer<BattlePlayerReference>(battle, true))
                if (reference.Player == player) return ValidPlayer(em, battle, player);
            return false;
        }

        // Called when the caller has already resolved a registered player and enumerated its buffer.
        private static bool ValidParticipant(EntityManager em, Entity battle, Entity player, Entity card) =>
            Belongs(em, card, battle) && em.HasComponent<CardOwner>(card)
            && em.GetComponentData<CardOwner>(card).Player == player
            && em.HasComponent<BattleSideAssignment>(card)
            && em.GetComponentData<BattleSideAssignment>(card).Side == em.GetComponentData<BattleSideAssignment>(player).Side
            && em.HasComponent<CardRuntimeID>(card) && em.GetComponentData<CardRuntimeID>(card).Value != 0
            && (em.HasComponent<CharacterTag>(card) != em.HasComponent<SkillTag>(card));

        public static bool IsParticipant(EntityManager em, Entity card, Entity battle)
        {
            if (!Belongs(em, card, battle) || !em.HasComponent<CardOwner>(card)) return false;
            Entity player = em.GetComponentData<CardOwner>(card).Player;
            return IsRegisteredPlayer(em, battle, player)
                && ValidParticipant(em, battle, player, card) && IsOnField(em, card, player);
        }

        public static bool IsCombatant(EntityManager em, Entity card, Entity battle) =>
            IsParticipant(em, card, battle) && em.HasComponent<CharacterTag>(card);

        public static bool IsFieldSkill(EntityManager em, Entity card, Entity battle) =>
            IsParticipant(em, card, battle) && em.HasComponent<SkillTag>(card);

        private static bool LivingCharacter(EntityManager em, Entity card) =>
            em.HasComponent<CharacterTag>(card) && !em.HasComponent<SkillTag>(card)
            && em.HasComponent<CurrentHealth>(card)
            && float.IsFinite(em.GetComponentData<CurrentHealth>(card).Value)
            && !CharacterLifecycle.IsDead(em, card);

        public static bool IsLivingCombatant(EntityManager em, Entity card, Entity battle) =>
            IsParticipant(em, card, battle) && LivingCharacter(em, card);

        // A reference may be a passive owner outside the field. Do not change passive semantics.
        // Validate its battle, player and side, but do not require the reference itself to be deployed.
        public static bool TryGetReferenceSide(EntityManager em, Entity battle, Entity reference, out BattleSide side)
        {
            side = default;
            if (!Belongs(em, reference, battle) || !em.HasComponent<CardOwner>(reference)
                || !em.HasComponent<BattleSideAssignment>(reference)) return false;
            Entity player = em.GetComponentData<CardOwner>(reference).Player;
            if (!IsRegisteredPlayer(em, battle, player)) return false;
            side = em.GetComponentData<BattleSideAssignment>(reference).Side;
            return side == em.GetComponentData<BattleSideAssignment>(player).Side;
        }

        /// <summary>Replace destination with living characters from the requested side relation.
        /// False means invalid reference/roster or overflow; never return partial targets on failure.
        /// Output is sorted by stable runtime ID, not Entity.Index or buffer order.</summary>
        public static bool TryCollectLivingCombatants(EntityManager em, Entity battle, Entity reference,
            bool sameSide, ref FixedList512Bytes<Entity> destination)
        {
            destination.Clear();
            if (!TryGetReferenceSide(em, battle, reference, out BattleSide side)) return false;
            return TryCollectForSide(em, battle, side, sameSide, ref destination);
        }

        public static bool TryCollectLivingCombatantsForPlayer(EntityManager em, Entity battle, Entity player,
            bool sameSide, ref FixedList512Bytes<Entity> destination)
        {
            destination.Clear();
            if (!IsRegisteredPlayer(em, battle, player)) return false;
            return TryCollectForSide(em, battle, em.GetComponentData<BattleSideAssignment>(player).Side,
                sameSide, ref destination);
        }

        private static bool TryCollectForSide(EntityManager em, Entity battle, BattleSide side,
            bool sameSide, ref FixedList512Bytes<Entity> destination)
        {
            foreach (var playerReference in em.GetBuffer<BattlePlayerReference>(battle, true))
            {
                Entity player = playerReference.Player;
                if (!ValidPlayer(em, battle, player)) { destination.Clear(); return false; }
                if ((em.GetComponentData<BattleSideAssignment>(player).Side == side) != sameSide) continue;
                foreach (var entry in em.GetBuffer<BattleParticipant>(player, true))
                {
                    Entity card = entry.Card;
                    if (!ValidParticipant(em, battle, player, card) || !LivingCharacter(em, card)) continue;
                    uint id = em.GetComponentData<CardRuntimeID>(card).Value;
                    // Prevent duplicate damage even if a malformed buffer repeats an entry.
                    bool duplicate = false;
                    for (int i = 0; i < destination.Length; i++)
                    {
                        if (destination[i] == card) { duplicate = true; break; }
                        if (em.GetComponentData<CardRuntimeID>(destination[i]).Value == id)
                        { destination.Clear(); return false; }
                    }
                    if (duplicate) continue;
                    if (destination.Length >= destination.Capacity) { destination.Clear(); return false; }
                    destination.Add(card);
                }
            }
            SortByRuntimeID(em, ref destination);
            return true;
        }

        public static void SortByRuntimeID(EntityManager em, ref FixedList512Bytes<Entity> targets)
        {
            for (int i = 1; i < targets.Length; i++)
            {
                Entity target = targets[i];
                uint id = RuntimeID(em, target);
                int j = i - 1;
                while (j >= 0 && RuntimeID(em, targets[j]) > id)
                {
                    targets[j + 1] = targets[j];
                    j--;
                }
                targets[j + 1] = target;
            }
        }

        private static uint RuntimeID(EntityManager em, Entity card) =>
            em.Exists(card) && em.HasComponent<CardRuntimeID>(card)
                ? em.GetComponentData<CardRuntimeID>(card).Value : 0;
    }
}
