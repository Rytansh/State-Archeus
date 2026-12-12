using Unity.Collections;

namespace Archeus.Battle.Runtime
{
    public struct ActionTargetTotals
    {
        public uint ActionID;
        public uint TargetID;
        public float Damage;
        public float HealthLost;
        public float HealingRequested;
        public float HealthRestored;
        public bool WasHit;

        public static void AddDamage(NativeList<ActionTargetTotals> totals, uint actionID, uint targetID,
            float damage, float healthLost)
        {
            int index = FindOrAdd(totals, actionID, targetID);
            if (index < 0)
                return;
            ref var total = ref totals.ElementAt(index);
            total.WasHit = true;
            total.Damage += damage;
            total.HealthLost += healthLost;
        }

        public static void AddHealing(NativeList<ActionTargetTotals> totals, uint actionID, uint targetID,
            float requested, float restored)
        {
            int index = FindOrAdd(totals, actionID, targetID);
            if (index < 0)
                return;
            ref var total = ref totals.ElementAt(index);
            total.HealingRequested += requested;
            total.HealthRestored += restored;
        }

        private static int FindOrAdd(NativeList<ActionTargetTotals> totals, uint actionID, uint targetID)
        {
            if (actionID == 0 || targetID == 0)
                return -1;
            for (int i = 0; i < totals.Length; i++)
            {
                ref var total = ref totals.ElementAt(i);
                if (total.ActionID == actionID && total.TargetID == targetID)
                    return i;
            }
            int index = totals.Length;
            totals.Add(new ActionTargetTotals { ActionID = actionID, TargetID = targetID });
            return index;
        }
    }
}
