namespace Archeus.Battle.Data.VM
{
    public struct AbilityInstruction
    {
        public AbilityOpcode Opcode;
        public int A;
        public int B;
        public int C;
        public AbilityInstructionFlags Flags;
        public Archeus.Battle.Scheduling.RestrictedAttemptPolicy RestrictedAttempt;
    }
}
