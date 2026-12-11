using System;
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

        foreach (var line in instructionLines)
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            var opcode = Enum.Parse<AbilityOpcode>(parts[0]);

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

    private static int ParseArgument(
        AbilityOpcode opcode,
        string arg,
        Dictionary<string, int> labels,
        Dictionary<uint, int> effectMap
    )
    {
        // labels always win
        if (labels.ContainsKey(arg))
            return labels[arg];

        switch (opcode)
        {
            // 🔵 FLOAT OPCODES
            case AbilityOpcode.PushConst:
            {
                if (!float.TryParse(arg, out var f))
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

            case AbilityOpcode.RequestActionControl:
                return (int)Enum.Parse<ActionControlKind>(arg);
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
    public AbilityInstructionFlags Flags;
    public RestrictedAttemptPolicy RestrictedAttempt;
}
