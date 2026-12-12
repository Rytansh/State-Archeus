namespace Archeus.Battle.Events.Payloads
{
    public struct HealingPayload
    {
        public float Requested;
        public float HealthBefore;
        public float HealthAfter;
        public float MaxHealth;
        public float Restored => HealthAfter - HealthBefore;
        public float Unapplied => Requested - Restored;
    }
}
