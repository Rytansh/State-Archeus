using System;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Runtime;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public enum GameplayMemoryScopeKind : byte { Behaviour, Character, Skill, Effect, Context, Action }

    public struct GameplayMemoryCounter : IComponentData { public ulong LastID; }

    public struct CardMemoryScope : IComponentData
    {
        public ulong ID;
        public bool Initialized;
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemoryScope : IBufferElementData
    {
        public ulong ID;
        public GameplayMemoryScopeKind Kind;
        public uint OwnerID;
        public ulong OriginID;
        public bool Retiring;
    }

    public struct GameplayMemoryDeclaration
    {
        public uint NameID;
        public GameplayValue Default;
        // A nonzero capacity declares a field indexed by stable character identity.
        public ushort KeyCapacity;
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemorySlot : IBufferElementData
    {
        public ulong ScopeID;
        public GameplayMemoryDeclaration Declaration;
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemoryEntry : IBufferElementData
    {
        public ulong ScopeID;
        public uint NameID;
        public uint Key;
        public GameplayValue Value;
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemoryBinding : IBufferElementData
    {
        public uint OwnerID;
        public int RegistrationID;
        public uint Alias;
        public ulong ScopeID;
    }

    public struct GameplayMemoryStore
    {
        public const int MaximumKeys = 256;
        public const int MaximumLocals = 16;

        private readonly EntityManager entities;
        private readonly Entity battle;
        private DynamicBuffer<GameplayMemoryScope> scopes;
        private DynamicBuffer<GameplayMemorySlot> slots;
        private DynamicBuffer<GameplayMemoryEntry> entries;
        private DynamicBuffer<GameplayMemoryBinding> bindings;

        public bool IsCreated => scopes.IsCreated;

        public static void AddBattleData(EntityCommandBuffer commands, Entity battle)
        {
            commands.AddComponent<GameplayMemoryCounter>(battle);
            commands.AddBuffer<GameplayMemoryScope>(battle);
            commands.AddBuffer<GameplayMemorySlot>(battle);
            commands.AddBuffer<GameplayMemoryEntry>(battle);
            commands.AddBuffer<GameplayMemoryBinding>(battle);
        }

        public GameplayMemoryStore(EntityManager entities, Entity battle)
        {
            this.entities = entities;
            this.battle = battle;
            scopes = entities.HasBuffer<GameplayMemoryScope>(battle) ? entities.GetBuffer<GameplayMemoryScope>(battle) : default;
            slots = scopes.IsCreated ? entities.GetBuffer<GameplayMemorySlot>(battle) : default;
            entries = scopes.IsCreated ? entities.GetBuffer<GameplayMemoryEntry>(battle) : default;
            bindings = scopes.IsCreated ? entities.GetBuffer<GameplayMemoryBinding>(battle) : default;
        }

        public ulong Create(GameplayMemoryScopeKind kind, uint ownerID, ulong originID,
            ReadOnlySpan<GameplayMemoryDeclaration> declarations)
        {
            for (int i = 0; i < declarations.Length; i++)
            {
                ValidateDeclaration(in declarations[i]);
                for (int j = 0; j < i; j++)
                    if (declarations[i].NameID == declarations[j].NameID)
                        throw new ArgumentException("Duplicate gameplay memory variable.", nameof(declarations));
            }
            ulong id = Allocate(kind, ownerID, originID);
            foreach (var declaration in declarations)
                slots.Add(new GameplayMemorySlot { ScopeID = id, Declaration = declaration });
            return id;
        }

        internal ulong Create(GameplayMemoryScopeKind kind, uint ownerID, ulong originID,
            ref BlobArray<GameplayMemoryDeclaration> declarations)
        {
            // The baker has already checked this immutable schema.
            ulong id = Allocate(kind, ownerID, originID);
            for (int i = 0; i < declarations.Length; i++)
                slots.Add(new GameplayMemorySlot { ScopeID = id, Declaration = declarations[i] });
            return id;
        }

        private ulong Allocate(GameplayMemoryScopeKind kind, uint ownerID, ulong originID)
        {
            if (!IsCreated || kind > GameplayMemoryScopeKind.Action)
                throw new InvalidOperationException("Gameplay memory storage or scope kind is invalid.");
            var counter = entities.GetComponentData<GameplayMemoryCounter>(battle);
            ulong id = checked(++counter.LastID);
            scopes.Add(new GameplayMemoryScope { ID = id, Kind = kind, OwnerID = ownerID, OriginID = originID });
            entities.SetComponentData(battle, counter);
            return id;
        }

        internal static void ValidateDeclaration(in GameplayMemoryDeclaration declaration)
        {
            if (declaration.NameID == 0 || !declaration.Default.IsValid || declaration.KeyCapacity > MaximumKeys)
                throw new ArgumentException("Invalid gameplay memory declaration.");
        }

        public bool TryGetScope(ulong scopeID, out GameplayMemoryScope scope)
        {
            if (IsCreated && scopeID != 0)
                foreach (var candidate in scopes)
                    if (candidate.ID == scopeID)
                    {
                        scope = candidate;
                        return true;
                    }
            scope = default;
            return false;
        }

        public bool Bind(Entity accessor, uint alias, ulong scopeID, int registrationOrder = -1)
        {
            if (!TryGetScope(scopeID, out var scope) || scope.Retiring || scope.Kind == GameplayMemoryScopeKind.Behaviour
                || alias == 0 || alias >= GameplayMemoryOperands.Origin || registrationOrder < -1
                || !BattlefieldQueries.Belongs(entities, accessor, battle)
                || !entities.HasComponent<CardRuntimeID>(accessor))
                return false;
            uint ownerID = entities.GetComponentData<CardRuntimeID>(accessor).Value;
            if (ownerID == 0 || (registrationOrder >= 0 && !BehaviourRegistration.TryFind(
                entities, accessor, registrationOrder, out _, out _)))
                return false;
            int index = FindBinding(ownerID, registrationOrder + 1, alias);
            var binding = new GameplayMemoryBinding
            {
                OwnerID = ownerID, RegistrationID = registrationOrder + 1, Alias = alias, ScopeID = scopeID,
            };
            if (index >= 0)
                bindings[index] = binding;
            else
                bindings.Add(binding);
            return true;
        }

        public bool Unbind(Entity accessor, uint alias, int registrationOrder = -1)
        {
            if (!IsCreated || !BattlefieldQueries.Belongs(entities, accessor, battle)
                || !entities.HasComponent<CardRuntimeID>(accessor))
                return false;
            int index = FindBinding(entities.GetComponentData<CardRuntimeID>(accessor).Value, registrationOrder + 1, alias);
            if (index < 0)
                return false;
            bindings.RemoveAt(index);
            return true;
        }

        private int FindBinding(uint ownerID, int registrationID, uint alias)
        {
            for (int i = 0; i < bindings.Length; i++)
            {
                var binding = bindings[i];
                if (binding.OwnerID == ownerID && binding.RegistrationID == registrationID && binding.Alias == alias)
                    return i;
            }
            return -1;
        }

        public ulong ResolveBinding(uint ownerID, int registrationOrder, uint alias)
        {
            if (!IsCreated)
                return 0;
            int index = FindBinding(ownerID, registrationOrder + 1, alias);
            if (index < 0 && registrationOrder >= 0)
                index = FindBinding(ownerID, 0, alias);
            return index >= 0 ? bindings[index].ScopeID : 0;
        }

        private bool TryDeclareAccess(ulong scope, uint name, GameplayValueType type, bool keyed,
            out GameplayMemoryDeclaration declaration)
        {
            if (IsCreated && scope != 0)
                foreach (var slot in slots)
                    if (slot.ScopeID == scope && slot.Declaration.NameID == name)
                    {
                        declaration = slot.Declaration;
                        return declaration.Default.Type == type && keyed == (declaration.KeyCapacity != 0);
                    }
            declaration = default;
            return false;
        }

        private int FindEntry(ulong scope, uint name, uint key)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry.ScopeID == scope && entry.NameID == name && entry.Key == key)
                    return i;
            }
            return -1;
        }

        public bool TryRead(ulong scope, uint name, GameplayValueType type, uint key, bool keyed,
            out GameplayValue value, out bool exists)
        {
            value = default;
            exists = false;
            if (!TryDeclareAccess(scope, name, type, keyed, out var declaration)
                || keyed != (key != 0))
                return false;
            int index = FindEntry(scope, name, key);
            exists = index >= 0;
            value = exists ? entries[index].Value : declaration.Default;
            return true;
        }

        public bool TryWrite(ulong scope, uint name, GameplayValue value, uint key, bool keyed)
        {
            if (!value.IsValid || !TryDeclareAccess(scope, name, value.Type, keyed, out var declaration)
                || keyed != (key != 0))
                return false;
            int index = FindEntry(scope, name, key);
            var entry = new GameplayMemoryEntry { ScopeID = scope, NameID = name, Key = key, Value = value };
            if (index >= 0)
            {
                entries[index] = entry;
                return true;
            }
            if (keyed)
            {
                int count = 0;
                foreach (var existing in entries)
                    if (existing.ScopeID == scope && existing.NameID == name)
                        count++;
                if (count >= declaration.KeyCapacity)
                    return false;
            }
            entries.Add(entry);
            return true;
        }

        public bool Reset(ulong scope, uint name, GameplayValueType type, uint key, bool keyed)
        {
            if (!TryDeclareAccess(scope, name, type, keyed, out _) || keyed != (key != 0))
                return false;
            int index = FindEntry(scope, name, key);
            if (index >= 0)
                entries.RemoveAt(index);
            return true;
        }

        public bool ClearKeys(ulong scope, uint name, GameplayValueType type)
        {
            if (!TryDeclareAccess(scope, name, type, true, out _))
                return false;
            for (int i = entries.Length - 1; i >= 0; i--)
                if (entries[i].ScopeID == scope && entries[i].NameID == name)
                    entries.RemoveAt(i);
            return true;
        }

        public bool TryNextKey(ulong scope, uint name, GameplayValueType type, uint after, out uint next)
        {
            next = 0;
            if (!TryDeclareAccess(scope, name, type, true, out _))
                return false;
            foreach (var entry in entries)
                if (entry.ScopeID == scope && entry.NameID == name && entry.Key > after
                    && (next == 0 || entry.Key < next))
                    next = entry.Key;
            return true;
        }

        // Call when a placed skill's gameplay lifetime ends. Its terminal event can still
        // read the owned scope and the final instance state of its registered behaviours.
        public bool ExpireSkill(Entity skill)
        {
            if (!BattlefieldQueries.Belongs(entities, skill, battle)
                || !entities.HasComponent<CardMemoryScope>(skill))
                return false;
            var card = entities.GetComponentData<CardMemoryScope>(skill);
            if (!TryGetScope(card.ID, out var scope) || scope.Kind != GameplayMemoryScopeKind.Skill || scope.Retiring)
                return false;
            var group = entities.GetComponentData<BattleEventGroupIDCounter>(battle);
            if (group.NextID == 0 || group.NextID == uint.MaxValue)
                return false;

            Retire(card.ID);
            BehaviourRegistration.RetireOrigin(entities, skill, BehaviourOriginKind.Skill, card.ID);
            entities.GetBuffer<BattleEvent>(battle).Add(new BattleEvent
            {
                Type = BattleEventType.SkillExpired,
                Scope = BattleEventScope.Global,
                Source = skill,
                Target = skill,
                OriginInstanceID = card.ID,
                StructuralData = new EventStructuralData { GroupID = group.NextID++ },
            });
            entities.SetComponentData(battle, group);
            return true;
        }

        public bool Retire(ulong id)
        {
            if (!IsCreated || id == 0)
                return false;
            for (int i = 0; i < scopes.Length; i++)
            {
                var scope = scopes[i];
                if (scope.ID != id)
                    continue;
                scope.Retiring = true;
                scopes[i] = scope;
                return true;
            }
            return false;
        }

        public bool DisposeScope(ulong id)
        {
            if (!IsCreated || id == 0)
                return false;
            for (int i = 0; i < scopes.Length; i++)
            {
                if (scopes[i].ID != id)
                    continue;
                for (int j = bindings.Length - 1; j >= 0; j--)
                    if (bindings[j].ScopeID == id) bindings.RemoveAt(j);
                for (int j = entries.Length - 1; j >= 0; j--)
                    if (entries[j].ScopeID == id) entries.RemoveAt(j);
                for (int j = slots.Length - 1; j >= 0; j--)
                    if (slots[j].ScopeID == id) slots.RemoveAt(j);
                scopes.RemoveAt(i);
                return true;
            }
            return false;
        }

        internal static void RemoveBehaviour(EntityManager entities, Entity battle, Entity owner,
            in BehaviourReference instance)
        {
            var store = new GameplayMemoryStore(entities, battle);
            if (!store.IsCreated)
                return;
            uint ownerID = entities.GetComponentData<CardRuntimeID>(owner).Value;
            for (int i = store.bindings.Length - 1; i >= 0; i--)
                if (store.bindings[i].OwnerID == ownerID && store.bindings[i].RegistrationID == instance.RegistrationID)
                    store.bindings.RemoveAt(i);
            store.DisposeScope(instance.MemoryScope);
        }

        internal static void FinishRetiredScopes(EntityManager entities, Entity battle)
        {
            var store = new GameplayMemoryStore(entities, battle);
            if (!store.IsCreated)
                return;
            for (int i = store.scopes.Length - 1; i >= 0; i--)
            {
                var scope = store.scopes[i];
                if (scope.Retiring || scope.Kind == GameplayMemoryScopeKind.Action)
                    store.DisposeScope(scope.ID);
            }
        }
    }
}
