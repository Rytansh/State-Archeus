using System;
using System.Collections.Generic;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.VM.Execution;
using Unity.Entities;

[Serializable]
public sealed class GameplayMemoryVariable
{
    public string Name;
    public GameplayValueType Type;
    public float FloatDefault;
    public long IntegerDefault;
    public bool BooleanDefault;
    public ulong ReferenceDefault;
    public ushort KeyCapacity;

    public GameplayValue Value() => Type switch
    {
        GameplayValueType.Float => GameplayValue.FromFloat(FloatDefault),
        GameplayValueType.Integer => GameplayValue.FromInteger(IntegerDefault),
        GameplayValueType.Boolean => GameplayValue.FromBoolean(BooleanDefault),
        _ => GameplayValue.FromID(Type, ReferenceDefault),
    };
}

public static class GameplayMemoryBaking
{
    public static void Write(ref BlobArray<GameplayMemoryDeclaration> destination, BlobBuilder builder,
        List<GameplayMemoryVariable> variables, string content, bool invocation = false)
    {
        int count = variables?.Count ?? 0;
        if (invocation && count > GameplayMemoryStore.MaximumLocals)
            throw new FormatException($"{content}: at most {GameplayMemoryStore.MaximumLocals} invocation variables are supported.");
        var output = builder.Allocate(ref destination, count);
        var names = new HashSet<uint>();
        for (int i = 0; i < count; i++)
        {
            var variable = variables[i];
            if (variable == null || string.IsNullOrWhiteSpace(variable.Name) || variable.Name.IndexOfAny(new[] { ' ', '\t', '\n', '\r' }) >= 0)
                throw new FormatException($"{content}: memory variables require a single-token name.");
            uint id = StableHash32.HashFromString(variable.Name);
            if (id == 0 || !names.Add(id))
                throw new FormatException($"{content}: duplicate or reserved memory name '{variable.Name}'.");
            var declaration = new GameplayMemoryDeclaration
            {
                NameID = id,
                Default = variable.Value(),
                KeyCapacity = variable.KeyCapacity,
            };
            if (!declaration.Default.IsValid || declaration.KeyCapacity > GameplayMemoryStore.MaximumKeys
                || (invocation && declaration.KeyCapacity != 0))
                throw new FormatException($"{content}: invalid memory type, default, or capacity for '{variable.Name}'.");
            output[i] = declaration;
        }
    }

    public static void Validate(List<InstructionDefinition> instructions, uint binding,
        List<GameplayMemoryVariable> variables, string content)
    {
        for (int i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            if (GameplayMemoryOperands.IsAccess(instruction.Opcode) && unchecked((uint)instruction.B) == binding)
                ValidateSlot(variables, unchecked((uint)instruction.A), (GameplayValueType)instruction.C,
                    GameplayMemoryOperands.IsKeyed(instruction.Opcode), $"{content}, instruction {i + 1}");
        }
    }

    public static void ValidateSlot(List<GameplayMemoryVariable> variables, uint id,
        GameplayValueType type, bool keyed, string content)
    {
        if (variables != null)
            foreach (var variable in variables)
                if (variable != null && StableHash32.HashFromString(variable.Name) == id
                    && variable.Type == type && keyed == (variable.KeyCapacity != 0))
                    return;
        throw new FormatException($"{content}: undeclared or incompatible memory variable {id:X8} ({type}).");
    }

    public static void ValidateTrigger(BehaviourTriggerDefinition trigger, BattleEventPhase bakedPhase, string content)
    {
        if (!Enum.IsDefined(typeof(OwnerLifecycleRequirement), trigger.OwnerLifecycle)
            || !Enum.IsDefined(typeof(ReactionTiming), trigger.Timing)
            || (trigger.OwnerLifecycle == OwnerLifecycleRequirement.OwnCommittedDeath
                && trigger.EventType != BattleEventType.EntityKilled)
            || (trigger.Timing != ReactionTiming.Default && bakedPhase != BattleEventPhase.PostResolution)
            || (trigger.Timing == ReactionTiming.AfterExecution && trigger.EventType == BattleEventType.InterruptionOccurred))
            throw new FormatException($"{content}: unsupported lifecycle eligibility or reaction timing.");
    }
}
