using Archeus.Battle.Data.Events;

namespace Archeus.Battle.Events.Context
{
    public enum InterruptionScope : byte
    {
        None,
        Action,
        Operation,
    }

    public enum EventResolutionOutcome : byte
    {
        Pending,
        Resolved,
        Interrupted,
        Cancelled,
        Restricted,
        Suppressed,
    }

    public static class InterceptionPolicy
    {
        // Opt in only at a source of work, before any of its consequences can be generated.
        public static InterruptionScope Scope(BattleEventType type) =>
            type switch
            {
                BattleEventType.ActionAttemptStarted => InterruptionScope.Action,
                BattleEventType.DamageRequested or BattleEventType.EffectApplicationRequested
                    or BattleEventType.HealingRequested or BattleEventType.RevivalRequested =>
                    InterruptionScope.Operation,
                _ => InterruptionScope.None,
            };

        public static int CompareCandidates(
            float initiativeA,
            uint ownerA,
            int registrationA,
            int triggerA,
            float initiativeB,
            uint ownerB,
            int registrationB,
            int triggerB
        )
        {
            int order = initiativeB.CompareTo(initiativeA);
            if (order == 0)
                order = ownerA.CompareTo(ownerB);
            if (order == 0)
                order = registrationA.CompareTo(registrationB);
            return order != 0 ? order : triggerA.CompareTo(triggerB);
        }
    }
}
