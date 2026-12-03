using System;
using System.Collections.Generic;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Scheduling;
using Unity.Entities;

// Only called by the content baker. No runtime asset lookup or reflection.
public static class CharacterActionBaking
{
    public static bool IsSupported(CharacterActionType type) =>
        type == CharacterActionType.NormalAttack
        || type == CharacterActionType.SuperchargedAttack
        || type == CharacterActionType.FinalTrumpSkill;

    public static void CollectPrograms(
        List<CharacterDefinition> characters,
        List<AbilityProgramDefinition> programs)
    {
        var actionIDs = new Dictionary<uint, CharacterActionDefinition>();
        var programIDs = new Dictionary<uint, AbilityProgramDefinition>();
        foreach (var program in programs)
            RegisterProgram(program, programIDs);

        foreach (var character in characters)
        {
            if (character.Actions == null) continue;
            var attached = new HashSet<uint>();
            foreach (var action in character.Actions)
            {
                if (action == null)
                    throw new InvalidOperationException($"{character.name}: null action reference.");
                uint id = action.DefinitionID;
                if (string.IsNullOrWhiteSpace(action.ID) || id == 0 || !attached.Add(id))
                    throw new InvalidOperationException($"{character.name}: empty or duplicate action ID '{action.ID}'.");
                if (actionIDs.TryGetValue(id, out var existing) && existing != action)
                    throw new InvalidOperationException($"Action ID collision: '{existing.ID}' and '{action.ID}'.");
                actionIDs[id] = action;
                if (!IsSupported(action.ActionType) || !Enum.IsDefined(typeof(ActionTargetMode), action.TargetMode)
                    || action.EnergyCost < 0 || action.Program == null)
                    throw new InvalidOperationException($"{action.name}: invalid queued action definition.");
                RegisterProgram(action.Program, programIDs);
                if (!programs.Contains(action.Program)) programs.Add(action.Program);
            }
        }
    }

    private static void RegisterProgram(AbilityProgramDefinition program,
        Dictionary<uint, AbilityProgramDefinition> ids)
    {
        if (program == null || string.IsNullOrWhiteSpace(program.ID))
            throw new InvalidOperationException("Ability program must have a nonempty ID.");
        uint id = StableHash32.HashFromString(program.ID);
        if (id == 0 || (ids.TryGetValue(id, out var existing) && existing != program))
            throw new InvalidOperationException($"Duplicate or reserved ability program ID: {program.ID}.");
        ids[id] = program;
    }

    public static void WriteBindings(ref BlobArray<ActionProgramBinding> destination,
        CharacterDefinition character, BlobBuilder builder, Dictionary<uint, int> programMap)
    {
        int count = character.Actions?.Count ?? 0;
        var output = builder.Allocate(ref destination, count);
        for (int i = 0; i < count; i++)
        {
            var action = character.Actions[i];
            if (!programMap.TryGetValue(StableHash32.HashFromString(action.Program.ID), out int index))
                throw new InvalidOperationException($"Missing baked program for {action.ID}.");
            output[i] = new ActionProgramBinding
            {
                Type = action.ActionType,
                DefinitionID = action.DefinitionID,
                ProgramIndex = index,
                TargetMode = action.TargetMode,
                EnergyCost = action.EnergyCost,
            };
        }
    }
}
