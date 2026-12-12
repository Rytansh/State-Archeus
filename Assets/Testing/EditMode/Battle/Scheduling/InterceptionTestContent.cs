using System;
using System.Collections.Generic;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Content.Registries;
using Unity.Collections;
using Unity.Entities;
using UnityEditor;
using UnityEngine;

namespace Archeus.Testing.Battle.Scheduling
{
    // Compiles the Inspector assets and synthetic triggers through the production blob writers.
    internal sealed class InterceptionTestContent : IDisposable
    {
        private readonly List<BehaviourDefinition> behaviours = new();
        private readonly List<AbilityProgramDefinition> programs = new();
        private readonly List<ScriptableObject> temporary = new();

        public InterceptionTestContent()
        {
            foreach (
                string name in new[]
                {
                    "InterruptAttempt",
                    "InsertSuperchargedAttack",
                    "GainAttention",
                }
            )
                programs.Add(
                    AssetDatabase.LoadAssetAtPath<AbilityProgramDefinition>(
                        $"Assets/Content/Authoring/Programs/{name}.asset"
                    )
                );
            behaviours.Add(
                AssetDatabase.LoadAssetAtPath<BehaviourDefinition>(
                    "Assets/Content/Authoring/Behaviours/KarathosInterception.asset"
                )
            );
        }

        public int ProgramCount => programs.Count;
        public AbilityProgramDefinition ProgramDefinition(int index) => programs[index];
        public BehaviourDefinition Behaviour(int index) => behaviours[index];
        public int EffectBehaviour = -1;
        public StackingBehaviour? EffectStacking;
        public readonly List<GameplayMemoryVariable> EffectMemory = new();
        public readonly List<GameplayMemoryVariable> SkillMemory = new();
        public int SkillBehaviour = -1;
        public const uint TestSkillID = 7281;

        public int Program(string source)
        {
            var program = ScriptableObject.CreateInstance<AbilityProgramDefinition>();
            program.ID = "program" + programs.Count;
            program.Source = source;
            programs.Add(program);
            temporary.Add(program);
            return programs.Count - 1;
        }

        public int Add(
            BattleEventType type,
            BattleEventPhase phase,
            string source,
            TriggerOwnerType owner = TriggerOwnerType.Any,
            int priority = 0,
            params EventConditionDefinition[] conditions
        )
        {
            var def = ScriptableObject.CreateInstance<BehaviourDefinition>();
            int definition = behaviours.Count;
            def.ID = "behaviour" + definition;
            temporary.Add(def);
            behaviours.Add(def);
            AddTrigger(definition, type, phase, source, owner, priority, conditions);
            return definition;
        }

        public int AddTrigger(int definition, BattleEventType type, BattleEventPhase phase, string source,
            TriggerOwnerType owner = TriggerOwnerType.Any, int priority = 0, params EventConditionDefinition[] conditions)
        {
            int program = Program(source);
            behaviours[definition].Triggers.Add(
                new BehaviourTriggerDefinition
                {
                    EventType = type,
                    Phase = phase,
                    Priority = priority,
                    OwnerType = owner,
                    VMProgramID = programs[program].ID,
                    Conditions = new List<EventConditionDefinition>(conditions),
                }
            );
            return program;
        }

        public BlobAssetReference<ContentBlobRegistry> Bake()
        {
            var builder = new BlobBuilder(Allocator.Temp);
            try
            {
                ref var registry = ref builder.ConstructRoot<ContentBlobRegistry>();
                var skills = builder.Allocate(ref registry.Skills, 1);
                skills[0].ID = TestSkillID;
                GameplayMemoryBaking.Write(ref skills[0].Memory, builder, SkillMemory, "test skill");
                if (SkillBehaviour >= 0)
                {
                    var grants = builder.Allocate(ref skills[0].BehaviourIndices, 1);
                    grants[0] = SkillBehaviour;
                }
                var effects = builder.Allocate(ref registry.Effects, 2);
                var attention = AssetDatabase.LoadAssetAtPath<EffectDefinition>(
                    "Assets/Content/Authoring/Effects/Attention.asset"
                );
                effects[0].ID = StableHash32.HashFromString(attention.ID);
                effects[0].StackBehaviour = EffectStacking ?? attention.StackBehaviour;
                GameplayMemoryBaking.Write(ref effects[0].Memory, builder, EffectMemory, "test effect");
                if (EffectBehaviour >= 0)
                {
                    var grants = builder.Allocate(ref effects[0].BehaviourIndices, 1);
                    grants[0] = EffectBehaviour;
                }
                var modifiers = builder.Allocate(ref effects[1].StatModifiers, 1);
                modifiers[0] = new StatModifier
                {
                    StatType = StatType.Initiative,
                    ModifierType = ModifierOperation.AddFlat,
                };
                var effectIDs = new Dictionary<uint, int> { { effects[0].ID, 0 } };
                var code = new List<List<InstructionDefinition>>();
                var programIDs = new Dictionary<uint, int>();
                var compiledPrograms = builder.Allocate(
                    ref registry.AbilityPrograms,
                    programs.Count
                );
                for (int i = 0; i < programs.Count; i++)
                {
                    programIDs.Add(StableHash32.HashFromString(programs[i].ID), i);
                    code.Add(AbilityProgramCompiler.Compile(programs[i].Source, effectIDs));
                    ContentDefinitionBaker.WriteProgram(
                        ref compiledPrograms[i],
                        programs[i],
                        ref builder,
                        code[i]
                    );
                }
                var compiledBehaviours = builder.Allocate(
                    ref registry.Behaviours,
                    behaviours.Count
                );
                for (int i = 0; i < behaviours.Count; i++)
                    ContentDefinitionBaker.WriteBehaviour(
                        ref compiledBehaviours[i],
                        behaviours[i],
                        ref builder,
                        programIDs,
                        code
                    );
                return builder.CreateBlobAssetReference<ContentBlobRegistry>(Allocator.Persistent);
            }
            finally
            {
                builder.Dispose();
            }
        }

        public void Dispose()
        {
            foreach (var obj in temporary)
                UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
