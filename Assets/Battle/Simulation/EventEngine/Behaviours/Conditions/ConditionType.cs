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
