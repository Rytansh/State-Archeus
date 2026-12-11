using Archeus.Battle.Data.Events;
using Unity.Entities;

namespace Archeus.Battle.Components.Stats
{
    // Suppresses this owner's ordinary reactions. The event and its resolver still run.
    public struct SuppressedReaction : IBufferElementData
    {
        public BattleEventType EventType;
        public BattleEventPhase Phase;

        public static bool Matches(
            EntityManager em,
            Entity owner,
            BattleEventType type,
            BattleEventPhase phase
        )
        {
            if (phase == BattleEventPhase.Interception || !em.HasBuffer<SuppressedReaction>(owner))
                return false;
            foreach (var rule in em.GetBuffer<SuppressedReaction>(owner, true))
                if (rule.EventType == type && rule.Phase == phase)
                    return true;
            return false;
        }
    }
}
