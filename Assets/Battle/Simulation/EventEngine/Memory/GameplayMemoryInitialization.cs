using System;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.VM.Execution;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Systems.Events
{
    public partial struct BattleEventProcessingSystem
    {
        private struct MemoryOwner : IComparable<MemoryOwner>
        {
            public Entity Entity;
            public uint ID;
            public int CompareTo(MemoryOwner other) => ID.CompareTo(other.ID);
        }

        private void InitializeGameplayMemory(ref SystemState state, ref BattleContext context)
        {
            var entities = context.Entities;
            var store = new GameplayMemoryStore(entities, context.Battle);
            if (!store.IsCreated)
                return;

            using var owners = new NativeList<MemoryOwner>(Allocator.Temp);
            foreach (var (runtimeID, owned, entity) in SystemAPI.Query<RefRO<CardRuntimeID>, RefRO<OwnedBattle>>()
                .WithAll<BehaviourReference>().WithEntityAccess())
                if (owned.ValueRO.Battle == context.Battle)
                    owners.Add(new MemoryOwner { Entity = entity, ID = runtimeID.ValueRO.Value });
            owners.Sort();

            uint characterAlias = GameplayMemoryOperands.Binding("Character");
            uint skillAlias = GameplayMemoryOperands.Binding("Skill");
            ref var registry = ref context.BattleRegistryReference.Value;
            foreach (var owner in owners)
            {
                var character = owner.Entity;
                if (entities.HasComponent<CardMemoryScope>(character)
                    && !entities.GetComponentData<CardMemoryScope>(character).Initialized)
                {
                    uint definition = entities.GetComponentData<CardDefinitionID>(character).Value;
                    ulong scope = 0;
                    if (entities.HasComponent<SkillTag>(character))
                    {
                        for (int i = 0; i < registry.Skills.Length; i++)
                        {
                            ref var skill = ref registry.Skills[i];
                            if (skill.ID != definition)
                                continue;
                            scope = store.CreateBaked(GameplayMemoryScopeKind.Skill, owner.ID, owner.ID, i);
                            store.Bind(character, skillAlias, scope);
                            break;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < registry.Characters.Length; i++)
                        {
                            ref var authored = ref registry.Characters[i];
                            if (authored.ID != definition)
                                continue;
                            if (authored.Memory.Length > 0)
                            {
                                scope = store.CreateBaked(GameplayMemoryScopeKind.Character, owner.ID, owner.ID, i);
                                store.Bind(character, characterAlias, scope);
                            }
                            break;
                        }
                    }
                    entities.SetComponentData(character, new CardMemoryScope { ID = scope, Initialized = true });
                    if (store.TryGetProvider(scope, GameplayMemoryScopeKind.Skill, out var provider))
                    {
                        var grants = entities.GetBuffer<BehaviourReference>(character);
                        for (int i = 0; i < grants.Length; i++)
                        {
                            var grant = grants[i];
                            if (grant.Origin.Kind != BehaviourOriginKind.Skill || grant.Origin.InstanceID != owner.ID)
                                continue;
                            grant.Origin.InstanceID = scope;
                            grant.Provider = provider;
                            grants[i] = grant;
                        }
                    }
                }

                var behaviours = entities.GetBuffer<BehaviourReference>(character);
                for (int i = 0; i < behaviours.Length; i++)
                {
                    var instance = behaviours[i];
                    if (instance.MemoryScope != 0 || (uint)instance.BehaviourIndex >= (uint)registry.Behaviours.Length)
                        continue;
                    ref var schema = ref registry.Behaviours[instance.BehaviourIndex].Memory;
                    if (schema.Length == 0)
                        continue;
                    instance.MemoryScope = store.CreateBaked(GameplayMemoryScopeKind.Behaviour, owner.ID,
                        BehaviourRegistration.Identity(owner.ID, BehaviourRegistration.Order(in instance, i)), instance.BehaviourIndex);
                    behaviours[i] = instance;
                }
            }
        }
    }
}
