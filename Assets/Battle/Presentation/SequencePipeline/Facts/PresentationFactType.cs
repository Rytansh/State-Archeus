namespace Archeus.Battle.Presentation.Facts
{
    public enum PresentationFactType : byte
    {
        ActionStarted,
        ActionCompleted,

        DamageApplied,
        EffectApplied,
        EffectRemoved,

        EntityKilled,
        SchedulerTransition,
        ActionInterrupted,
        ActionCancelled,
        ActionFailed,

        PhaseChanged,
        ActionRestricted,
        EntityRevived,
        HealingApplied,
    }
}
