using Archeus.Battle.Presentation.State;

namespace Archeus.Battle.Presentation.Facts
{
    public struct PresentationFactPayload
    {
        public BattleVisibleState PhaseState;
        public PresentationHitPayload HitPayload;
        public PresentationLifecyclePayload Lifecycle;
        public Archeus.Battle.Presentation.State.SchedulerFactPayload Scheduler;
    }

    public struct PresentationLifecyclePayload
    {
        public uint DeathOrdinal;
        public float Health;
    }

    public struct PresentationHitPayload
    {
        public float Damage;
        public bool IsCrit;

        public float HealthBefore;
        public float HealthAfter;
    }
}
