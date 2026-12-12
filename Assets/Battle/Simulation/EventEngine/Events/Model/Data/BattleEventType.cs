namespace Archeus.Battle.Data.Events
{
    public enum BattleEventType : ushort
    {
        TestEvent,

        //(Turn Related Events)
        TurnStarted,
        TurnEnded,
        PhaseStarted,
        PhaseEnded,

        //(Intent Related Events)
        ActionDeclared,
        AbilityActivated,
        CardPlaced,

        //(Resource Related Events)
        ResourceChanged,

        //(Damage Related Events)
        DamageRequested,
        DamageConfirmed,
        DamageCalculated,
        DamageMitigated,
        DamageFinalised,
        DamageResolved,
        DamageApplied,
        DamageReceived,

        //(Effect Related Events)

        EffectApplicationRequested,
        EffectApplicationResolved,
        EffectApplied,
        EffectRemoved,
        EffectExpired,

        //(Status Related Events)
        EntityKilled,
        ReactionTriggered,
        ActionAttemptStarted,
        ActionPerformed,
        InterruptionOccurred,
        DeathRequested,
        DeathResolved,
        RevivalRequested,
        RevivalResolved,
        EntityRevived,
        HealingRequested,
        ActionCompleted,
        BehaviourExpired,
        SkillExpired,
    }

    public enum BattleEventScope : byte
    {
        Targeted,
        Global,
    }

    public enum BattleEventPhase
    {
        PreResolution,
        Resolution,
        PostResolution,
        Interception,
    }

    public enum OwnerLifecycleRequirement : byte
    {
        Alive, Dead, Any, OwnCommittedDeath,
    }

    public enum ReactionTiming : byte
    {
        Default, DuringSettlement, AfterExecution,
    }

    public enum EventValueType
    {
        DamageBase,
        DamageFinal,
        DamageMultiplier,
        HealthLost,
    }
}
