using System;
using System.Globalization;
using System.Collections.Generic;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Scheduling;
using Archeus.Battle.VM;

public static class AbilityProgramCompiler
{
    public static List<InstructionDefinition> Compile(
        string source,
        Dictionary<uint, int> effectMap
    )
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return new List<InstructionDefinition>
            {
                new InstructionDefinition { Opcode = AbilityOpcode.End },
            };
        }

        var lines = source.Split('\n');

        Dictionary<string, int> labels = new();
        List<string> instructionLines = new();

        // PASS 1: collect labels
        int instructionIndex = 0;

        foreach (var raw in lines)
        {
            var line = raw.Trim();

            if (string.IsNullOrEmpty(line))
                continue;

            if (line.EndsWith(":"))
            {
                string label = line.TrimEnd(':');
                labels[label] = instructionIndex;
            }
            else
            {
                instructionLines.Add(line);
                instructionIndex++;
            }
        }

        // PASS 2: build instructions
        List<InstructionDefinition> instructions = new();
        var memorySymbols = new GameplayMemorySymbols();

        foreach (var line in instructionLines)
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            var opcode = Enum.Parse<AbilityOpcode>(parts[0]);

            if (GameplayMemoryOperands.IsAccess(opcode))
            {
                if (parts.Length != 4 || !Enum.TryParse<GameplayValueType>(parts[3], out var type)
                    || type == GameplayValueType.Invalid || !Enum.IsDefined(typeof(GameplayValueType), type))
                    throw new FormatException($"{opcode} takes a binding, variable name and gameplay value type.");
                string location = $"Instruction {instructions.Count + 1}";
                uint name = memorySymbols.Variable(parts[2], location);
                uint binding = memorySymbols.Binding(parts[1], location);
                if ((binding == GameplayMemoryOperands.Origin || binding == GameplayMemoryOperands.CausingAction)
                    && GameplayMemoryOperands.IsWrite(opcode))
                    throw new FormatException($"{parts[1]} is a read-only memory binding.");
                if (binding == GameplayMemoryOperands.Local && GameplayMemoryOperands.IsKeyed(opcode))
                    throw new FormatException("Invocation memory has scalar slots.");
                instructions.Add(new InstructionDefinition
                {
                    Opcode = opcode, A = unchecked((int)name), B = unchecked((int)binding), C = (int)type,
                    MemoryVariable = parts[2], MemoryBinding = parts[1],
                });
                continue;
            }

            if (opcode is AbilityOpcode.PushInt or AbilityOpcode.PushBool or AbilityOpcode.PushRef
                or AbilityOpcode.Heal or AbilityOpcode.Revive or AbilityOpcode.PushActionTotal or AbilityOpcode.PushActionTargetTotal
                or AbilityOpcode.PushTargetStat
                && parts.Length != 2)
                throw new FormatException($"{opcode} takes one operand.");
            if (opcode == AbilityOpcode.TryInterrupt && parts.Length != 1)
                throw new FormatException("TryInterrupt takes no arguments. Its trigger selects the scope.");

            int A = 0;

            if (parts.Length > 1)
            {
                A = ParseArgument(opcode, parts[1], labels, effectMap);
            }
            instructions.Add(
                new InstructionDefinition
                {
                    Opcode = opcode,
                    A = A,
                    B =
                        opcode == AbilityOpcode.RequestActionControl && parts.Length > 2
                            ? (
                                Enum.TryParse<CharacterActionType>(parts[2], out var action)
                                    ? (int)action
                                    : int.Parse(parts[2])
                            )
                            : 0,
                    C =
                        opcode == AbilityOpcode.RequestActionControl && parts.Length > 3
                            ? int.Parse(parts[3])
                            : 0,
                    Flags = AbilityOpcodeSemantics.GetFlags(opcode),
                    RestrictedAttempt = opcode == AbilityOpcode.RequestActionControl
                        ? ReadRestrictedAttempt(parts, (ActionControlKind)A) : default,
                }
            );
        }

        return instructions;
    }

    private static RestrictedAttemptPolicy ReadRestrictedAttempt(string[] parts, ActionControlKind kind)
    {
        if (parts.Length <= 4) return RestrictedAttemptPolicy.RejectRestricted;
        if (parts.Length != 5 || parts[4] != nameof(RestrictedAttemptPolicy.ObserveRestricted)
            || !ActionQueueAlgorithms.InsertsAutomaticAttempt(kind))
            throw new FormatException("ObserveRestricted is available only on automatic action insertion controls.");
        return RestrictedAttemptPolicy.ObserveRestricted;
    }

    public static BattleEventPhase ValidateTrigger(BattleEventType type, BattleEventPhase phase,
        List<InstructionDefinition> instructions, string programID)
    {
        // Old attempt triggers expressed exclusive decisions as PreResolution controls.
        // Promote them at bake time, and apply the same read-only program contract.
        if (type == BattleEventType.ActionAttemptStarted && phase == BattleEventPhase.PreResolution
            && instructions.Exists(i => i.Opcode == AbilityOpcode.RequestActionControl
                && AbilityOpcodeSemantics.AllowsInterception(i.Opcode, i.A)))
            phase = BattleEventPhase.Interception;

        if (phase == BattleEventPhase.Interception
            && Archeus.Battle.Events.Context.InterceptionPolicy.Scope(type) == Archeus.Battle.Events.Context.InterruptionScope.None)
            throw new FormatException($"{programID}: {type} has no pre-commit interception boundary.");
        foreach (var instruction in instructions)
        {
            if (phase == BattleEventPhase.Interception
                && (!AbilityOpcodeSemantics.AllowsInterception(instruction.Opcode, instruction.A)
                    || (instruction.Opcode == AbilityOpcode.RequestActionControl && type != BattleEventType.ActionAttemptStarted)))
                throw new FormatException($"{programID}: {instruction.Opcode} is invalid during interception of {type}.");
            if (phase != BattleEventPhase.Interception &&
                (instruction.Opcode == AbilityOpcode.TryInterrupt ||
                    (instruction.Opcode == AbilityOpcode.RequestActionControl &&
                     AbilityOpcodeSemantics.AllowsInterception(instruction.Opcode, instruction.A))))
                throw new FormatException($"{programID}: {instruction.Opcode} requires a pre-commit Interception trigger.");
        }
        return phase;
    }

    private static int ReadEnum<T>(string argument) where T : struct, Enum
    {
        if (!Enum.TryParse<T>(argument, out var value) || !Enum.IsDefined(typeof(T), value))
            throw new FormatException($"Invalid {typeof(T).Name}: {argument}.");
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static int ParseArgument(
        AbilityOpcode opcode,
        string arg,
        Dictionary<string, int> labels,
        Dictionary<uint, int> effectMap
    )
    {
        if ((opcode is AbilityOpcode.Jump or AbilityOpcode.JumpIfTrue or AbilityOpcode.JumpIfFalse)
            && labels.TryGetValue(arg, out int destination))
            return destination;

        switch (opcode)
        {
            // 🔵 FLOAT OPCODES
            case AbilityOpcode.PushConst:
            {
                if (!float.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || !float.IsFinite(f))
                    throw new Exception($"PUSH_CONST requires float: {arg}");

                return VMEncoding.EncodeFloat(f);
            }

            // 🔵 ENUM OPCODES
            case AbilityOpcode.PushEventValue:
            case AbilityOpcode.ModifyEventValue:
            {
                if (!Enum.TryParse<EventValueType>(arg, out var ev))
                    throw new Exception($"Invalid EventValueType: {arg}");

                return (int)ev;
            }

            case AbilityOpcode.PushInt:
                return int.Parse(arg, CultureInfo.InvariantCulture);
            case AbilityOpcode.PushBool:
                return bool.Parse(arg) ? 1 : 0;
            case AbilityOpcode.PushRef:
                return ReadEnum<GameplayReference>(arg);
            case AbilityOpcode.Heal:
            case AbilityOpcode.Revive:
                return ReadEnum<HealthAmount>(arg);
            case AbilityOpcode.PushActionTotal:
            case AbilityOpcode.PushActionTargetTotal:
                return ReadEnum<ActionTotal>(arg);
            case AbilityOpcode.RequestActionControl:
                return (int)Enum.Parse<ActionControlKind>(arg);
            case AbilityOpcode.PushTargetStat:
            case AbilityOpcode.PushInheritedStat:
            case AbilityOpcode.PushStat:
                return int.Parse(arg);
            case AbilityOpcode.SelectTarget:
            {
                if (!Enum.TryParse<TargetSelectionType>(arg, out var targetType))
                    throw new Exception($"Invalid TargetSelectionType: {arg}");

                return (int)targetType;
            }

            case AbilityOpcode.ApplyEffect:
            {
                uint effectID = StableHash32.HashFromString(arg);

                if (!effectMap.TryGetValue(effectID, out int effectIndex))
                {
                    throw new Exception($"Effect not found: {arg}");
                }

                return effectIndex;
            }

            // 🔵 INT OPCODES
            case AbilityOpcode.LoadState:
            case AbilityOpcode.StoreState:
            case AbilityOpcode.Jump:
            case AbilityOpcode.JumpIfTrue:
            case AbilityOpcode.JumpIfFalse:
            {
                if (!int.TryParse(arg, out var i))
                    throw new Exception($"Opcode {opcode} requires int: {arg}");

                return i;
            }

            // 🔵 DEFAULT (no arg or unused)
            default:
                return 0;
        }
    }
}

[System.Serializable]
public class InstructionDefinition
{
    public AbilityOpcode Opcode;
    public int A;
    public int B;
    public int C;
    public string MemoryVariable;
    public string MemoryBinding;
    public AbilityInstructionFlags Flags;
    public RestrictedAttemptPolicy RestrictedAttempt;
}
