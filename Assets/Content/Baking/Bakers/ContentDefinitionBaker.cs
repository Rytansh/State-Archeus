using System.Collections.Generic;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Data.Events;
using Archeus.Content.Blobs;
using Archeus.Content.Registries;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;

public class ContentDefinitionBaker : Baker<ContentDefinitionAuthoring>
{
    public override void Bake(ContentDefinitionAuthoring authoring)
    {
        List<CharacterDefinition> validCharacterDefinitions =
            CharacterDefinitionParser.FilterValidCharacterDefinitions(
                authoring.CharacterDefinitions
            );
        List<SkillDefinition> validSkillDefinitions =
            SkillDefinitionParser.FilterValidSkillDefinitions(authoring.SkillDefinitions);
        List<BehaviourDefinition> validBehaviourDefinitions =
            BehaviourDefinitionParser.FilterValidBehaviourDefinitions(
                authoring.BehaviourDefinitions
            );
        List<AbilityProgramDefinition> validAbilityProgramDefinitions =
            AbilityProgramDefinitionParser.FilterValidAbilityProgramDefinitions(
                authoring.AbilityProgramDefinitions
            );
        List<EffectDefinition> validEffectDefinitions =
            EffectDefinitionParser.FilterValidEffectDefinitions(authoring.EffectDefinitions);
        // Track referenced assets so edits invalidate the baked registry.
        foreach (var character in validCharacterDefinitions)
        {
            DependsOn(character);
            if (character.Actions == null) continue;
            foreach (var action in character.Actions)
            {
                DependsOn(action);
                if (action != null)
                {
                    DependsOn(action.Program);
#if UNITY_EDITOR
                    string path = UnityEditor.AssetDatabase.GetAssetPath(action);
                    if (!path.Contains("/Resources/Archeus/Actions/"))
                        throw new System.InvalidOperationException(
                            $"Action {action.ID} must be in Resources/Archeus/Actions for the MVP presentation lookup.");
#endif
                }
            }
        }
        CharacterActionBaking.CollectPrograms(validCharacterDefinitions, validAbilityProgramDefinitions);
        foreach (var program in validAbilityProgramDefinitions) DependsOn(program);
        foreach (var behaviour in validBehaviourDefinitions) DependsOn(behaviour);
        foreach (var effect in validEffectDefinitions) DependsOn(effect);
        Entity ContentRegistryEntity = GetEntity(TransformUsageFlags.None);

        var programIDToIndex = new Dictionary<uint, int>();
        var behaviourIDToIndex = new Dictionary<uint, int>();
        var effectIDToIndex = new Dictionary<uint, int>();

        for (int i = 0; i < validAbilityProgramDefinitions.Count; i++)
        {
            uint id = StableHash32.HashFromString(validAbilityProgramDefinitions[i].ID);
            programIDToIndex[id] = i;
        }

        for (int i = 0; i < validBehaviourDefinitions.Count; i++)
        {
            uint id = StableHash32.HashFromString(validBehaviourDefinitions[i].ID);
            behaviourIDToIndex[id] = i;
        }

        for (int i = 0; i < validEffectDefinitions.Count; i++)
        {
            uint id = StableHash32.HashFromString(validEffectDefinitions[i].ID);
            effectIDToIndex[id] = i;
        }

        using (BlobBuilder builder = new BlobBuilder(Allocator.Temp))
        {
            ref ContentBlobRegistry root = ref builder.ConstructRoot<ContentBlobRegistry>();
            BlobBuilderArray<CharacterDefinitionBlob> charactersToBake = builder.Allocate(
                ref root.Characters,
                validCharacterDefinitions.Count
            );
            BlobBuilderArray<SkillDefinitionBlob> skillsToBake = builder.Allocate(
                ref root.Skills,
                validSkillDefinitions.Count
            );
            BlobBuilderArray<BehaviourDefinitionBlob> behavioursToBake = builder.Allocate(
                ref root.Behaviours,
                validBehaviourDefinitions.Count
            );
            BlobBuilderArray<AbilityProgram> programsToBake = builder.Allocate(
                ref root.AbilityPrograms,
                validAbilityProgramDefinitions.Count
            );
            BlobBuilderArray<EffectBlob> effectsToBake = builder.Allocate(
                ref root.Effects,
                validEffectDefinitions.Count
            );

            BakeAllCharacters(
                validCharacterDefinitions,
                ref charactersToBake,
                builder,
                behaviourIDToIndex,
                programIDToIndex
            );
            BakeAllSkills(validSkillDefinitions, ref skillsToBake, builder, behaviourIDToIndex);
            var compiled = BakeAllPrograms(
                validAbilityProgramDefinitions,
                ref programsToBake,
                builder,
                effectIDToIndex
            );
            foreach (var character in validCharacterDefinitions)
                if (character.Actions != null)
                    foreach (var action in character.Actions)
                    {
                        var instructions = compiled[programIDToIndex[StableHash32.HashFromString(action.Program.ID)]];
                        GameplayMemoryBaking.Validate(instructions, GameplayMemoryOperands.Instance, null, action.ID);
                        GameplayMemoryBaking.Validate(instructions, GameplayMemoryOperands.Action, action.Program.ActionMemory, action.ID);
                        GameplayMemoryBaking.Validate(instructions, GameplayMemoryOperands.Binding("Character"), character.Memory, action.ID);
                        AbilityProgramCompiler.ValidateTrigger(Archeus.Battle.Data.Events.BattleEventType.ActionPerformed,
                            Archeus.Battle.Data.Events.BattleEventPhase.Resolution,
                            instructions, action.Program.ID);
                    }
            BakeAllBehaviours(validBehaviourDefinitions, ref behavioursToBake, builder, programIDToIndex, compiled);
            BakeAllEffects(validEffectDefinitions, ref effectsToBake, builder, behaviourIDToIndex);

            BlobAssetReference<ContentBlobRegistry> registryReference =
                builder.CreateBlobAssetReference<ContentBlobRegistry>(Allocator.Persistent);
            AddBlobAsset(ref registryReference, out Hash128 blobHash);

            AddComponent(
                ContentRegistryEntity,
                new ContentBlobRegistryComponent { BlobRegistryReference = registryReference }
            );
        }
    }

    private static void BakeAllCharacters(
        List<CharacterDefinition> characterDefs,
        ref BlobBuilderArray<CharacterDefinitionBlob> outputArray,
        BlobBuilder builder,
        Dictionary<uint, int> behaviourMap,
        Dictionary<uint, int> programMap
    )
    {
        for (int i = 0; i < characterDefs.Count; i++)
        {
            WriteCharacter(ref outputArray[i], characterDefs[i], ref builder, behaviourMap, programMap);
            Logging.Info(
                LogCategory.Content,
                "Baked character " + characterDefs[i].Name + " successfully."
            );
        }
    }

    private static void BakeAllSkills(
        List<SkillDefinition> skillDefs,
        ref BlobBuilderArray<SkillDefinitionBlob> outputArray,
        BlobBuilder builder,
        Dictionary<uint, int> behaviourMap
    )
    {
        for (int i = 0; i < skillDefs.Count; i++)
        {
            WriteSkill(ref outputArray[i], skillDefs[i], ref builder, behaviourMap);
            Logging.Info(
                LogCategory.Content,
                "Baked skill " + skillDefs[i].Name + " successfully."
            );
        }
    }

    private static void BakeAllBehaviours(
        List<BehaviourDefinition> behaviourDefs,
        ref BlobBuilderArray<BehaviourDefinitionBlob> outputArray,
        BlobBuilder builder,
        Dictionary<uint, int> programMap,
        List<List<InstructionDefinition>> compiled
    )
    {
        for (int i = 0; i < behaviourDefs.Count; i++)
        {
            WriteBehaviour(ref outputArray[i], behaviourDefs[i], ref builder, programMap, compiled);
            Logging.Info(
                LogCategory.Content,
                "Baked behaviour " + behaviourDefs[i].name + " successfully."
            );
        }
    }

    private static List<List<InstructionDefinition>> BakeAllPrograms(
        List<AbilityProgramDefinition> programDefs,
        ref BlobBuilderArray<AbilityProgram> outputArray,
        BlobBuilder builder,
        Dictionary<uint, int> effectMap
    )
    {
        var compiled = new List<List<InstructionDefinition>>(programDefs.Count);
        for (int i = 0; i < programDefs.Count; i++)
        {
            var code = AbilityProgramCompiler.Compile(programDefs[i].Source, effectMap);
            compiled.Add(code);
            WriteProgram(ref outputArray[i], programDefs[i], ref builder, code);
            Logging.Info(
                LogCategory.Content,
                "Baked program " + programDefs[i].name + " successfully."
            );
        }
        return compiled;
    }

    private static void BakeAllEffects(
        List<EffectDefinition> effectDefs,
        ref BlobBuilderArray<EffectBlob> outputArray,
        BlobBuilder builder,
        Dictionary<uint, int> behaviourMap
    )
    {
        for (int i = 0; i < effectDefs.Count; i++)
        {
            WriteEffect(ref outputArray[i], effectDefs[i], ref builder, behaviourMap);
            Logging.Info(
                LogCategory.Content,
                "Baked effect " + effectDefs[i].name + " successfully."
            );
        }
    }

    //########### Writers ###########//
    private static void WriteCharacter(
        ref CharacterDefinitionBlob blob,
        CharacterDefinition def,
        ref BlobBuilder builder,
        Dictionary<uint, int> behaviourMap,
        Dictionary<uint, int> programMap
    )
    {
        blob.ID = StableHash32.HashFromString(def.ID);
        GameplayMemoryBaking.Write(ref blob.Memory, builder, def.Memory, def.ID);
        blob.Rarity = (byte)def.Rarity;
        blob.BattleType = (byte)def.BattleType;
        blob.Speciality = (byte)def.Speciality;

        ref var stats = ref blob.CharacterBlobBaseStats;

        stats.MaxHealth = def.CharacterBaseStats.MaxHealth;
        stats.Attack = def.CharacterBaseStats.Attack;
        stats.Defense = def.CharacterBaseStats.Defense;
        stats.CritDMG = def.CharacterBaseStats.CritDMG;
        stats.CritRATE = def.CharacterBaseStats.CritRATE;
        stats.DOTDMGBonus = def.CharacterBaseStats.DOTDMGBonus;
        stats.SustainPOWER = def.CharacterBaseStats.SustainPOWER;
        stats.Authority = def.CharacterBaseStats.Authority;
        stats.Stability = def.CharacterBaseStats.Stability;
        stats.Reactivity = def.CharacterBaseStats.Reactivity;
        stats.Observation = def.CharacterBaseStats.Observation;
        stats.Initiative = def.CharacterBaseStats.Initiative;
        stats.ALLDMGBonus = def.CharacterBaseStats.ALLDMGBonus;

        blob.NormalAttackID = StableHash32.HashFromString(def.NormalAttackID);
        blob.SuperchargedAttackID = StableHash32.HashFromString(def.SuperchargedAttackID);
        blob.FinalTrumpSkillID = StableHash32.HashFromString(def.FinalTrumpSkillID);
        CharacterActionBaking.WriteBindings(ref blob.Actions, def, builder, programMap);

        var behaviourIndices = builder.Allocate(ref blob.BehaviourIndices, def.BehaviourIDs.Count);

        for (int i = 0; i < def.BehaviourIDs.Count; i++)
        {
            uint behaviourID = StableHash32.HashFromString(def.BehaviourIDs[i]);

            if (!behaviourMap.TryGetValue(behaviourID, out int behaviourIndex))
            {
                Logging.Error(
                    LogCategory.System,
                    $"Behaviour not found for ID {def.BehaviourIDs[i]}"
                );

                behaviourIndex = -1;
            }

            behaviourIndices[i] = behaviourIndex;
        }
    }

    private static void WriteSkill(
        ref SkillDefinitionBlob blob,
        SkillDefinition def,
        ref BlobBuilder builder,
        Dictionary<uint, int> behaviourMap
    )
    {
        blob.ID = StableHash32.HashFromString(def.ID);
        GameplayMemoryBaking.Write(ref blob.Memory, builder, def.Memory, def.ID);
        blob.Rarity = (byte)def.Rarity;
        blob.Speciality = (byte)def.Speciality;

        blob.Duration = def.Duration;

        blob.SkillBlobBaseStats.Attack = def.SkillBaseStats.Attack;
        blob.SkillBlobBaseStats.Defense = def.SkillBaseStats.Defense;
        blob.SkillBlobBaseStats.Health = def.SkillBaseStats.Health;

        blob.NormalAbilityID = StableHash32.HashFromString(def.NormalAbilityID);
        blob.DelayAndImprovementAbilityID = StableHash32.HashFromString(
            def.DelayAndImprovementAbilityID
        );
        var behaviourIndices = builder.Allocate(ref blob.BehaviourIndices, def.BehaviourIDs.Count);

        for (int i = 0; i < def.BehaviourIDs.Count; i++)
        {
            uint behaviourID = StableHash32.HashFromString(def.BehaviourIDs[i]);

            if (!behaviourMap.TryGetValue(behaviourID, out int behaviourIndex))
            {
                Logging.Error(
                    LogCategory.System,
                    $"Behaviour not found for ID {def.BehaviourIDs[i]}"
                );

                behaviourIndex = -1;
            }

            behaviourIndices[i] = behaviourIndex;
        }
    }

    public static void WriteBehaviour(
        ref BehaviourDefinitionBlob blob,
        BehaviourDefinition def,
        ref BlobBuilder builder,
        Dictionary<uint, int> programMap,
        List<List<InstructionDefinition>> compiled
    )
    {
        blob.ID = StableHash32.HashFromString(def.ID);
        GameplayMemoryBaking.Write(ref blob.Memory, builder, def.Memory, def.ID);
        var triggers = builder.Allocate(ref blob.Triggers, def.Triggers.Count);
        for (int i = 0; i < def.Triggers.Count; i++)
        {
            var trigger = def.Triggers[i];
            ref var blobListener = ref triggers[i];
            blobListener.EventType = trigger.EventType;
            blobListener.OwnerType = trigger.OwnerType;
            blobListener.OwnerLifecycle = trigger.OwnerLifecycle;
            blobListener.Timing = trigger.Timing;
            uint programID = StableHash32.HashFromString(trigger.VMProgramID);
            if (!programMap.TryGetValue(programID, out int programIndex))
            {
                throw new System.InvalidOperationException($"{def.ID}: missing trigger program {trigger.VMProgramID}.");
            }
            blobListener.Phase = AbilityProgramCompiler.ValidateTrigger(trigger.EventType, trigger.Phase,
                compiled[programIndex], trigger.VMProgramID);
            GameplayMemoryBaking.ValidateTrigger(trigger, blobListener.Phase, $"{def.ID} trigger {i}");
            GameplayMemoryBaking.Validate(compiled[programIndex], GameplayMemoryOperands.Instance,
                def.Memory, $"{def.ID} / {trigger.VMProgramID}");
            blobListener.VMProgramIndex = programIndex;
            blobListener.Priority = trigger.Priority;

            var conditions = builder.Allocate(
                ref blobListener.Conditions,
                trigger.Conditions.Count
            );
            for (int j = 0; j < trigger.Conditions.Count; j++)
            {
                var defCondition = trigger.Conditions[j];
                var bakedCondition = new EventConditionBlob
                {
                    Type = defCondition.Type,
                    Target = defCondition.Target,
                    Value = defCondition.Value,
                    ReferenceID = defCondition.ReferenceID,
                };
                if (defCondition.Type is ConditionType.MemoryCompare or ConditionType.MemoryKeyCompare
                    or ConditionType.MemoryHasKey or ConditionType.MemoryMissingKey)
                {
                    bakedCondition.MemoryBinding = GameplayMemoryOperands.Binding(defCondition.MemoryBinding);
                    bakedCondition.MemoryVariable = StableHash32.HashFromString(defCondition.MemoryVariable);
                    bakedCondition.MemoryType = defCondition.MemoryType;
                    bakedCondition.MemoryComparison = defCondition.MemoryComparison;
                    bakedCondition.MemoryOperand = defCondition.MemoryOperand?.Value() ?? default;
                    if (bakedCondition.MemoryBinding == GameplayMemoryOperands.Local || bakedCondition.MemoryVariable == 0
                        || !System.Enum.IsDefined(typeof(GameplayValueType), bakedCondition.MemoryType)
                        || bakedCondition.MemoryType == GameplayValueType.Invalid)
                        throw new System.FormatException($"{def.ID} trigger {i}: invalid memory condition.");
                    if ((defCondition.Type is ConditionType.MemoryCompare or ConditionType.MemoryKeyCompare)
                        && (bakedCondition.MemoryOperand.Type != bakedCondition.MemoryType
                            || !bakedCondition.MemoryOperand.TryCompare(bakedCondition.MemoryOperand,
                                bakedCondition.MemoryComparison, out _)))
                        throw new System.FormatException($"{def.ID} trigger {i}: incompatible memory condition operand.");
                    if (bakedCondition.MemoryBinding == GameplayMemoryOperands.Instance)
                        GameplayMemoryBaking.ValidateSlot(def.Memory, bakedCondition.MemoryVariable,
                            bakedCondition.MemoryType, defCondition.Type != ConditionType.MemoryCompare, def.ID);
                }
                conditions[j] = bakedCondition;
            }
        }
    }

    public static void WriteProgram(
        ref AbilityProgram blob,
        AbilityProgramDefinition def,
        ref BlobBuilder builder,
        List<InstructionDefinition> compiled
    )
    {
        blob.ID = StableHash32.HashFromString(def.ID);
        GameplayMemoryBaking.Write(ref blob.InvocationMemory, builder, def.InvocationMemory, def.ID, invocation: true);
        GameplayMemoryBaking.Write(ref blob.ActionMemory, builder, def.ActionMemory, def.ID);
        GameplayMemoryBaking.Validate(compiled, GameplayMemoryOperands.Local, def.InvocationMemory, def.ID);

        var instructions = builder.Allocate(ref blob.Instructions, compiled.Count);

        for (int i = 0; i < compiled.Count; i++)
        {
            var defInstr = compiled[i];

            instructions[i] = new AbilityInstruction
            {
                Opcode = defInstr.Opcode,

                A = defInstr.A,
                B = defInstr.B,
                C = defInstr.C,
                RestrictedAttempt = defInstr.RestrictedAttempt,

                Flags = defInstr.Flags,
            };
        }
    }

    private static void WriteEffect(
        ref EffectBlob blob,
        EffectDefinition def,
        ref BlobBuilder builder,
        Dictionary<uint, int> behaviourMap
    )
    {
        blob.ID = StableHash32.HashFromString(def.ID);
        GameplayMemoryBaking.Write(ref blob.Memory, builder, def.Memory, def.ID);

        blob.StackBehaviour = def.StackBehaviour;

        var modifiers = builder.Allocate(ref blob.StatModifiers, def.StatModifiers.Count);

        for (int i = 0; i < def.StatModifiers.Count; i++)
        {
            var defModifier = def.StatModifiers[i];

            modifiers[i] = new StatModifier
            {
                StatType = defModifier.StatType,
                ModifierType = defModifier.ModifierType,
            };
        }

        var behaviourIndices = builder.Allocate(ref blob.BehaviourIndices, def.BehaviourIDs.Count);

        for (int i = 0; i < def.BehaviourIDs.Count; i++)
        {
            uint behaviourID = StableHash32.HashFromString(def.BehaviourIDs[i]);

            if (!behaviourMap.TryGetValue(behaviourID, out int behaviourIndex))
            {
                Logging.Error(
                    LogCategory.System,
                    $"Behaviour not found for ID {def.BehaviourIDs[i]}"
                );

                behaviourIndex = -1;
            }

            behaviourIndices[i] = behaviourIndex;
        }
    }
}
