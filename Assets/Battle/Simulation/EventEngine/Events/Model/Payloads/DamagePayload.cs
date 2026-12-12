namespace Archeus.Battle.Events.Payloads
{
    public struct DamagePayload
    {
        public float AttackMultiplier;
        public float CritMultiplier;
        public float BaseDamage;
        public float FinalDamage;
        public float HealthLost;

        public bool DidCrit;
        public bool IsFlat;
    }
}
