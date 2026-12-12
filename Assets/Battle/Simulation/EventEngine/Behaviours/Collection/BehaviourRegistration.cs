using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Runtime;
using Archeus.Content.Registries;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public enum BehaviourOriginKind : byte
    {
        Intrinsic, Leader, Resonance, Skill, Effect, Transformation, Summon, Other,
    }

    public enum BehaviourActivation : byte { Enabled, Disabled, Retiring }

    public struct BehaviourOrigin
    {
        public BehaviourOriginKind Kind;
        public ulong InstanceID;
    }

    public static class BehaviourRegistration
    {
        public static int Order(in BehaviourReference instance, int index) =>
            instance.RegistrationID == 0 ? index : instance.RegistrationID - 1;

        public static ulong Identity(uint ownerID, int order) =>
            ((ulong)ownerID << 32) | (uint)(order + 1);

        public static bool TryFind(EntityManager entities, Entity owner, int order, out int index,
            out BehaviourReference instance)
        {
            instance = default;
            index = -1;
            if (order < 0 || !entities.HasBuffer<BehaviourReference>(owner))
                return false;
            var behaviours = entities.GetBuffer<BehaviourReference>(owner, true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                var candidate = behaviours[i];
                if (Order(in candidate, i) != order)
                    continue;
                index = i;
                instance = candidate;
                return true;
            }
            return false;
        }

        public static int Register(EntityManager entities, Entity battle, Entity owner, int definitionIndex,
            BehaviourOrigin origin = default)
        {
            if (!BattlefieldQueries.Belongs(entities, owner, battle)
                || !entities.HasComponent<BehaviourRegistrationCounter>(owner)
                || !entities.HasBuffer<BehaviourReference>(owner)
                || !entities.HasBuffer<BehaviourRuntimeState>(owner)
                || !entities.HasComponent<BattleContentRegistry>(battle))
                throw new ArgumentException("The behaviour owner and content registry must belong to the battle.");
            var registry = entities.GetComponentData<BattleContentRegistry>(battle).BattleRegistryReference;
            if (!registry.IsCreated || (uint)definitionIndex >= (uint)registry.Value.Behaviours.Length)
                throw new ArgumentOutOfRangeException(nameof(definitionIndex));

            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            var states = entities.GetBuffer<BehaviourRuntimeState>(owner);
            if (behaviours.Length != states.Length)
                throw new InvalidOperationException("Behaviour registrations and compatibility slots are misaligned.");
            var counter = Normalize(entities, owner, behaviours);
            if (counter.LastID == int.MaxValue)
                throw new InvalidOperationException("Behaviour registration identities exhausted.");

            int id = ++counter.LastID;
            var instance = new BehaviourReference { BehaviourIndex = definitionIndex, RegistrationID = id, Origin = origin };
            ref var schema = ref registry.Value.Behaviours[definitionIndex].Memory;
            if (schema.Length > 0)
            {
                uint ownerID = entities.GetComponentData<CardRuntimeID>(owner).Value;
                instance.MemoryScope = new GameplayMemoryStore(entities, battle).Create(GameplayMemoryScopeKind.Behaviour,
                    ownerID, Identity(ownerID, id - 1), ref schema);
            }
            behaviours.Add(instance);
            states.Add(default);
            entities.SetComponentData(owner, counter);
            return id - 1;
        }

        private static BehaviourRegistrationCounter Normalize(EntityManager entities, Entity owner,
            DynamicBuffer<BehaviourReference> behaviours)
        {
            var counter = entities.GetComponentData<BehaviourRegistrationCounter>(owner);
            for (int i = 0; i < behaviours.Length; i++)
            {
                var instance = behaviours[i];
                if (instance.RegistrationID == 0)
                {
                    instance.RegistrationID = i + 1;
                    behaviours[i] = instance;
                }
                counter.LastID = Math.Max(counter.LastID, instance.RegistrationID);
            }
            return counter;
        }

        public static bool SetEnabled(EntityManager entities, Entity owner, int order, bool enabled)
        {
            if (!TryFind(entities, owner, order, out int index, out var instance)
                || instance.Activation == BehaviourActivation.Retiring)
                return false;
            var activation = enabled ? BehaviourActivation.Enabled : BehaviourActivation.Disabled;
            if (activation == instance.Activation)
                return true;
            instance.Revision = checked(instance.Revision + 1);
            instance.Activation = activation;
            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            behaviours[index] = instance;
            return true;
        }

        public static bool Unregister(EntityManager entities, Entity battle, Entity owner, int order)
        {
            if (!BattlefieldQueries.Belongs(entities, owner, battle)
                || !TryFind(entities, owner, order, out int index, out var instance)
                || instance.Activation == BehaviourActivation.Retiring)
                return false;
            Remove(entities, battle, owner, index);
            return true;
        }

        public static int UnregisterOrigin(EntityManager entities, Entity battle, Entity owner, BehaviourOrigin origin)
        {
            if (!BattlefieldQueries.Belongs(entities, owner, battle)
                || !entities.HasBuffer<BehaviourReference>(owner))
                return 0;
            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            int removed = 0;
            for (int i = behaviours.Length - 1; i >= 0; i--)
            {
                var instance = behaviours[i];
                if (instance.Activation == BehaviourActivation.Retiring
                    || instance.Origin.Kind != origin.Kind || instance.Origin.InstanceID != origin.InstanceID)
                    continue;
                Remove(entities, battle, owner, i);
                removed++;
            }
            return removed;
        }

        public static bool Retire(EntityManager entities, Entity battle, Entity owner, int order,
            BattleEventType reason = BattleEventType.BehaviourExpired)
        {
            if (reason is not (BattleEventType.BehaviourExpired or BattleEventType.SkillExpired
                or BattleEventType.EffectExpired or BattleEventType.EffectRemoved))
                throw new ArgumentOutOfRangeException(nameof(reason));
            if (!BattlefieldQueries.Belongs(entities, owner, battle)
                || !TryFind(entities, owner, order, out int index, out var instance)
                || instance.Activation == BehaviourActivation.Retiring)
                return false;
            var queue = entities.GetBuffer<BattleEvent>(battle);
            var counter = entities.GetComponentData<BattleEventGroupIDCounter>(battle);
            if (counter.NextID == 0 || counter.NextID == uint.MaxValue)
                return false;
            instance.Revision = checked(instance.Revision + 1);
            instance.Activation = BehaviourActivation.Retiring;
            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            behaviours[index] = instance;
            queue.Add(new BattleEvent
            {
                Type = reason,
                Scope = BattleEventScope.Targeted,
                Source = owner,
                Target = owner,
                StructuralData = new EventStructuralData { GroupID = counter.NextID++ },
                BehaviourInstanceID = Identity(entities.GetComponentData<CardRuntimeID>(owner).Value, order),
                OriginInstanceID = instance.Origin.InstanceID,
            });
            entities.SetComponentData(battle, counter);
            return true;
        }

        internal static void RetireOrigin(EntityManager entities, Entity owner, BehaviourOriginKind kind, ulong originID)
        {
            if (originID == 0 || !entities.HasBuffer<BehaviourReference>(owner))
                return;
            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            for (int i = 0; i < behaviours.Length; i++)
            {
                var instance = behaviours[i];
                if (instance.Origin.Kind != kind || instance.Origin.InstanceID != originID
                    || instance.Activation == BehaviourActivation.Retiring)
                    continue;
                instance.Activation = BehaviourActivation.Retiring;
                instance.Revision = checked(instance.Revision + 1);
                behaviours[i] = instance;
            }
        }

        internal static void FinishRetirements(EntityManager entities, Entity battle, Entity owner)
        {
            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            for (int i = behaviours.Length - 1; i >= 0; i--)
                if (behaviours[i].Activation == BehaviourActivation.Retiring)
                    Remove(entities, battle, owner, i);
        }

        private static void Remove(EntityManager entities, Entity battle, Entity owner, int index)
        {
            var behaviours = entities.GetBuffer<BehaviourReference>(owner);
            var counter = Normalize(entities, owner, behaviours);
            entities.SetComponentData(owner, counter);
            var instance = behaviours[index];
            GameplayMemoryStore.RemoveBehaviour(entities, battle, owner, in instance);
            behaviours.RemoveAt(index);
            entities.GetBuffer<BehaviourRuntimeState>(owner).RemoveAt(index);
        }

        internal static bool MatchesActivation(in BehaviourReference instance, uint ownerID,
            int order, in BattleEvent evt) =>
            instance.Activation == BehaviourActivation.Enabled
            || (instance.Activation == BehaviourActivation.Retiring
                && (evt.Type is BattleEventType.BehaviourExpired or BattleEventType.SkillExpired
                    or BattleEventType.EffectExpired or BattleEventType.EffectRemoved)
                && (evt.BehaviourInstanceID == Identity(ownerID, order)
                    || (evt.BehaviourInstanceID == 0 && evt.OriginInstanceID != 0
                        && evt.OriginInstanceID == instance.Origin.InstanceID
                        && ((evt.Type == BattleEventType.SkillExpired && instance.Origin.Kind == BehaviourOriginKind.Skill)
                            || (evt.Type is BattleEventType.EffectExpired or BattleEventType.EffectRemoved
                                && instance.Origin.Kind == BehaviourOriginKind.Effect)))));

        internal static bool MatchesLifecycle(EntityManager entities, Entity owner,
            OwnerLifecycleRequirement requirement, in BattleEvent evt) =>
            requirement switch
            {
                OwnerLifecycleRequirement.Alive => !CharacterLifecycle.IsDead(entities, owner),
                OwnerLifecycleRequirement.Dead => CharacterLifecycle.IsDead(entities, owner),
                OwnerLifecycleRequirement.Any => true,
                OwnerLifecycleRequirement.OwnCommittedDeath => evt.Type == BattleEventType.EntityKilled && evt.Target == owner,
                _ => false,
            };
    }
}
