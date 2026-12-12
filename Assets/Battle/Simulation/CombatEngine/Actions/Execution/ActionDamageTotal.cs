using Unity.Collections;

namespace Archeus.Battle.Runtime
{
    public struct ActionDamageTotal
    {
        public uint ActionID;
        public uint TargetID;
        public float Damage;
        public float HealthLost;

        public static void Add(NativeList<ActionDamageTotal> totals, uint actionID, uint targetID,
            float damage, float healthLost)
        {
            if (actionID == 0 || targetID == 0)
                return;
            for (int i = 0; i < totals.Length; i++)
            {
                var total = totals[i];
                if (total.ActionID != actionID || total.TargetID != targetID)
                    continue;
                total.Damage += damage;
                total.HealthLost += healthLost;
                totals[i] = total;
                return;
            }
            totals.Add(new ActionDamageTotal
            {
                ActionID = actionID, TargetID = targetID, Damage = damage, HealthLost = healthLost,
            });
        }
    }
}
