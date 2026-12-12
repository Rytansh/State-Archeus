namespace Archeus.Battle.Data.Events
{
    public enum ConditionType
    {
        HPBelowPercent,
        HPBelowFlat,
        HPAbovePercent,
        HPAboveFlat,
        DamageAbove,
        DamageBelow,
        RuntimeIDEquals,
        ActionTypeEquals,
        SourceIsOtherAlly,
        EnergyAtLeast,
        FromInterceptionTrigger,
        CanAttemptAutomaticAction,
        FromInterruptionResponse,
        InterruptedEventTypeEquals,
        OwnerIsActionTarget,
        SourceIsEnemy,
        MemoryCompare,
        MemoryKeyCompare,
        MemoryHasKey,
        MemoryMissingKey,
        OwnerOnField,
        ActiveTurnIsAlly,
        ActiveTurnIsEnemy,
        FromOwnOrigin,
        FromOwnBehaviour,
        FromOwnTrigger,
        NotFromOwnBehaviour,
        NotFromOwnTrigger,
        FromBehaviourDefinition,
        NotFromBehaviourDefinition,
    }

    public enum ConditionTarget
    {
        Self,
        Target,
        Source,
        InterruptedSource,
        InterruptedActionSource,
        InterruptedActionTarget,
    }

    public enum TriggerOwnerType
    {
        Any,
        Source,
        Target,
    }
}
