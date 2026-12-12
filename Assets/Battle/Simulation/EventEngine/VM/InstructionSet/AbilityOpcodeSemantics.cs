using Archeus.Battle.Scheduling;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;

namespace Archeus.Battle.VM
{
    public static class AbilityOpcodeSemantics
    {
        public static bool IsCurrentControl(ActionControlKind kind) =>
            kind is ActionControlKind.InterruptCurrent or ActionControlKind.CancelCurrent or ActionControlKind.ReplaceCurrent;

        public static bool AllowsInterception(AbilityOpcode opcode, int a) => opcode switch
        {
            AbilityOpcode.PushConst or AbilityOpcode.PushStat or AbilityOpcode.PushInheritedStat
                or AbilityOpcode.PushEventValue or AbilityOpcode.LoadState
                or AbilityOpcode.Add or AbilityOpcode.Sub or AbilityOpcode.Mul or AbilityOpcode.Div
                or AbilityOpcode.Equal or AbilityOpcode.Greater or AbilityOpcode.GreaterEqual
                or AbilityOpcode.Less or AbilityOpcode.LessEqual or AbilityOpcode.Jump
                or AbilityOpcode.JumpIfFalse or AbilityOpcode.JumpIfTrue or AbilityOpcode.End
                or AbilityOpcode.TryInterrupt or AbilityOpcode.PushInt or AbilityOpcode.PushBool
                or AbilityOpcode.PushRef or AbilityOpcode.ToFloat or AbilityOpcode.SelectReference
                or AbilityOpcode.LoadMemory or AbilityOpcode.LoadKeyed or AbilityOpcode.HasKey
                or AbilityOpcode.NextKey or AbilityOpcode.PushActionTotal or AbilityOpcode.PushActionTargetTotal
                or AbilityOpcode.NotEqual or AbilityOpcode.PushTargetStat => true,
            AbilityOpcode.SelectTarget => a is (int)TargetSelectionType.PrimaryTarget or (int)TargetSelectionType.Self
                or (int)TargetSelectionType.AllEnemies or (int)TargetSelectionType.AllAllies,
            AbilityOpcode.RequestActionControl => a >= 0 && a <= byte.MaxValue && IsCurrentControl((ActionControlKind)a),
            _ => false,
        };

        public static AbilityInstructionFlags GetFlags(AbilityOpcode opcode)
        {
            return opcode switch
            {
                AbilityOpcode.DealDamage or AbilityOpcode.DealFlatDamage => AbilityInstructionFlags.GameplayOperation
                    | AbilityInstructionFlags.StartsActionHit,

                AbilityOpcode.ApplyEffect or AbilityOpcode.Heal or AbilityOpcode.Revive => AbilityInstructionFlags.GameplayOperation,

                _ => AbilityInstructionFlags.None,
            };
        }
    }
}
