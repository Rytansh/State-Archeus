namespace Archeus.Battle.Data.VM
{
    public enum AbilityOpcode : byte
    {
        PushConst,
        PushStat,
        PushEventValue,
        LoadState,

        StoreState,
        ModifyEventValue,
        SelectTarget,

        Add,
        Sub,
        Mul,
        Div,

        Equal,
        Greater,
        GreaterEqual,
        Less,
        LessEqual,

        DealDamage,
        ApplyEffect,
        CheckTargetHP,

        Jump,
        JumpIfFalse,
        JumpIfTrue,
        End,
        RequestActionControl,
        PushInheritedStat,
        TryInterrupt,
        DealFlatDamage,
        Heal,
        Revive,
        PushInt,
        PushBool,
        PushRef,
        ToFloat,
        SelectReference,
        LoadMemory,
        StoreMemory,
        ResetMemory,
        LoadKeyed,
        StoreKeyed,
        HasKey,
        RemoveKey,
        NextKey,
        ClearKeys,
        PushActionTotal,
        PushActionTargetTotal,
        NotEqual,
        PushOperationSucceeded,
        PushTargetStat,
    }
}
