namespace Archeus.Battle.Events.Payloads
{
    public struct EventPayload
    {
        public InterruptionPayload Interruption;
        public FlowPayload Flow;
        public ResourcePayload Resource;
        public DamagePayload Damage;
        public StatusPayload Status;
        public CombatPayload Combat;
        public EffectPayload Effect;
        public LifecyclePayload Lifecycle;
        public HealingPayload Healing;
    }
}
