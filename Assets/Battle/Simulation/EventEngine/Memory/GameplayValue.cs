using System;

namespace Archeus.Battle.Data.VM
{
    public enum GameplayValueType : byte
    {
        Invalid, Float, Integer, Boolean, Character, Runtime, Turn, Action, Operation,
    }

    public enum MemoryComparison : byte { Equal, Greater, GreaterEqual, Less, LessEqual, NotEqual }

    public enum GameplayReference : byte
    {
        Owner, Source, Target, Turn, Action, Operation, Behaviour, Origin, Effect, InterruptedOperation,
        DeathOrdinal, CausingAction, ResponsibleCharacter, CausingOperation, Phase, Grant,
        GameplaySource, CausalSource, OriginatingBehaviour, OriginatingTrigger,
    }

    public enum HealthAmount : byte { Flat, FractionOfMax }

    public enum ActionTotal : byte { Damage, HealthLost, TargetsHit, HealingRequested, HealthRestored, TargetsAffected }

    public struct GameplayValue
    {
        public GameplayValueType Type;
        private ulong bits;

        public float Float => BitConverter.Int32BitsToSingle(unchecked((int)bits));
        public long Integer => unchecked((long)bits);
        public ulong ID => bits;

        public static GameplayValue FromFloat(float value) => new GameplayValue
        {
            Type = GameplayValueType.Float,
            bits = unchecked((uint)BitConverter.SingleToInt32Bits(value)),
        };

        public static GameplayValue FromInteger(long value) => new GameplayValue
        {
            Type = GameplayValueType.Integer, bits = unchecked((ulong)value),
        };

        public static GameplayValue FromBoolean(bool value) => new GameplayValue
        {
            Type = GameplayValueType.Boolean, bits = value ? 1UL : 0UL,
        };

        public static GameplayValue FromID(GameplayValueType type, ulong id) => FromBits(type, id);

        internal static GameplayValue FromBits(GameplayValueType type, ulong id) => new GameplayValue
        {
            Type = type, bits = id,
        };

        public bool IsValid => Type switch
        {
            GameplayValueType.Float => float.IsFinite(Float),
            GameplayValueType.Integer or GameplayValueType.Runtime => true,
            GameplayValueType.Boolean => bits <= 1,
            GameplayValueType.Character or GameplayValueType.Turn or GameplayValueType.Action
                or GameplayValueType.Operation => bits <= uint.MaxValue,
            _ => false,
        };

        public bool TryCompare(GameplayValue other, MemoryComparison comparison, out bool result)
        {
            result = false;
            if (Type != other.Type || !IsValid || !other.IsValid
                || (comparison is not (MemoryComparison.Equal or MemoryComparison.NotEqual)
                    && Type is GameplayValueType.Boolean or GameplayValueType.Character or GameplayValueType.Runtime))
                return false;
            int order = Type switch
            {
                GameplayValueType.Float => Float.CompareTo(other.Float),
                GameplayValueType.Integer => Integer.CompareTo(other.Integer),
                _ => bits.CompareTo(other.bits),
            };
            result = comparison switch
            {
                MemoryComparison.Equal => order == 0,
                MemoryComparison.NotEqual => order != 0,
                MemoryComparison.Greater => order > 0,
                MemoryComparison.GreaterEqual => order >= 0,
                MemoryComparison.Less => order < 0,
                MemoryComparison.LessEqual => order <= 0,
                _ => false,
            };
            return comparison <= MemoryComparison.NotEqual;
        }

        public static bool TryArithmetic(AbilityOpcode operation, GameplayValue a, GameplayValue b, out GameplayValue result)
        {
            result = default;
            if (a.Type != b.Type || !a.IsValid || !b.IsValid
                || operation is not (AbilityOpcode.Add or AbilityOpcode.Sub or AbilityOpcode.Mul or AbilityOpcode.Div))
                return false;
            if (a.Type == GameplayValueType.Float)
            {
                float value = operation switch
                {
                    AbilityOpcode.Add => a.Float + b.Float,
                    AbilityOpcode.Sub => a.Float - b.Float,
                    AbilityOpcode.Mul => a.Float * b.Float,
                    AbilityOpcode.Div => a.Float / b.Float,
                    _ => float.NaN,
                };
                result = FromFloat(value);
                return result.IsValid;
            }
            if (a.Type != GameplayValueType.Integer || (operation == AbilityOpcode.Div && b.Integer == 0))
                return false;
            try
            {
                result = FromInteger(checked(operation switch
                {
                    AbilityOpcode.Add => a.Integer + b.Integer,
                    AbilityOpcode.Sub => a.Integer - b.Integer,
                    AbilityOpcode.Mul => a.Integer * b.Integer,
                    AbilityOpcode.Div => a.Integer / b.Integer,
                    _ => throw new ArgumentOutOfRangeException(nameof(operation)),
                }));
                return true;
            }
            catch (OverflowException)
            {
                return false;
            }
        }
    }

    public static class GameplayMemoryOperands
    {
        public const uint Local = 0;
        public const uint Instance = uint.MaxValue;
        public const uint Action = uint.MaxValue - 1;
        public const uint Origin = uint.MaxValue - 2;
        public const uint CausingAction = uint.MaxValue - 3;

        public static bool IsKeyed(AbilityOpcode opcode) => opcode is
            AbilityOpcode.LoadKeyed or AbilityOpcode.StoreKeyed or AbilityOpcode.HasKey
            or AbilityOpcode.RemoveKey or AbilityOpcode.NextKey or AbilityOpcode.ClearKeys;

        public static bool IsWrite(AbilityOpcode opcode) => opcode is AbilityOpcode.StoreMemory or AbilityOpcode.ResetMemory
            or AbilityOpcode.StoreKeyed or AbilityOpcode.RemoveKey or AbilityOpcode.ClearKeys;

        public static bool IsAccess(AbilityOpcode opcode) =>
            IsKeyed(opcode) || opcode is AbilityOpcode.LoadMemory or AbilityOpcode.StoreMemory or AbilityOpcode.ResetMemory;

        public static uint Binding(string name)
        {
            switch (name)
            {
                case "Local": return Local;
                case "Instance": return Instance;
                case "Action": return Action;
                case "Origin": return Origin;
                case "CausingAction": return CausingAction;
            }
            uint id = StableHash32.HashFromString(name);
            if (id == 0 || id >= CausingAction)
                throw new FormatException($"Reserved memory binding hash for {name}.");
            return id;
        }
    }
}
