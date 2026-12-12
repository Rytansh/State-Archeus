using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Runtime;
using Archeus.Content.Registries;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public enum GameplayMemoryScopeKind : byte { Behaviour, Character, Skill, Effect, Context, Action }
    public enum GameplayMemoryAccess : byte { ReadWrite, ReadOnly }

    // A provider is minted from an actual provider scope. An externally supplied behaviour
    // origin tag carries no such handle and never authorizes VM access.
    public struct GameplayProvider : IEquatable<GameplayProvider>
    {
        public ulong ID { get; internal set; }
        public ulong BattleID { get; internal set; }
        public GameplayMemoryScopeKind Kind { get; internal set; }
        public uint OwnerID { get; internal set; }

        public bool IsSet => ID != 0;
        public bool Equals(GameplayProvider other) => ID == other.ID && BattleID == other.BattleID && Kind == other.Kind && OwnerID == other.OwnerID;
        public override bool Equals(object other) => other is GameplayProvider provider && Equals(provider);
        public override int GetHashCode() => HashCode.Combine(ID, BattleID, Kind, OwnerID);
    }

    public struct GameplayMemoryCounter : IComponentData { public ulong LastID; }

    public struct CardMemoryScope : IComponentData
    {
        public ulong ID;
        public bool Initialized;
    }

    public interface IGameplayMemoryRow
    {
        GameplayMemoryKey SortKey { get; }
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemoryScope : IBufferElementData, IGameplayMemoryRow
    {
        public ulong ID;
        public GameplayMemoryScopeKind Kind;
        public uint OwnerID;
        public ulong OriginID;
        public int SchemaIndexPlusOne;
        public bool Retiring;

        public GameplayMemoryKey SortKey => new(ID);
    }

    public struct GameplayMemoryDeclaration
    {
        public uint NameID;
        public GameplayValue Default;
        // A nonzero capacity declares a field indexed by stable character identity.
        public ushort KeyCapacity;
    }

    public struct GameplayMemoryFieldValue
    {
        public uint NameID;
        public GameplayValue Value;
    }

    // This buffer stores declarations from native callers. Baked scopes use their shared
    // definition blob and leave this buffer empty.
    [InternalBufferCapacity(0)]
    public struct GameplayMemorySlot : IBufferElementData, IGameplayMemoryRow
    {
        public ulong ScopeID;
        public GameplayMemoryDeclaration Declaration;

        public GameplayMemoryKey SortKey => new(ScopeID, Declaration.NameID);
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemoryEntry : IBufferElementData, IGameplayMemoryRow
    {
        public ulong ScopeID;
        public uint NameID;
        public uint Key;
        public GameplayValue Value;

        public GameplayMemoryKey SortKey => new(ScopeID, NameID, Key);
    }

    [InternalBufferCapacity(0)]
    public struct GameplayMemoryBinding : IBufferElementData, IGameplayMemoryRow
    {
        public uint OwnerID;
        public int RegistrationID;
        public uint Alias;
        public ulong ScopeID;
        public GameplayMemoryScopeKind ScopeKind;
        public GameplayMemoryAccess Access;

        public GameplayMemoryKey SortKey => new(OwnerID, (uint)RegistrationID, Alias);
    }

    public struct GameplayMemoryStore
    {
        public const int MaximumKeys = 256;
        public const int MaximumLocals = 16;

        private readonly EntityManager entities;
        private readonly Entity battle;
        private readonly ulong battleID;
        private readonly BlobAssetReference<ContentBlobRegistry> registry;
        private DynamicBuffer<GameplayMemoryScope> scopes;
        private DynamicBuffer<GameplayMemorySlot> slots;
        private DynamicBuffer<GameplayMemoryEntry> entries;
        private DynamicBuffer<GameplayMemoryBinding> bindings;

        public bool IsCreated => scopes.IsCreated;

        private readonly struct BufferKeys<T> : IGameplayMemoryKeyList where T : unmanaged, IBufferElementData, IGameplayMemoryRow
        {
            private readonly DynamicBuffer<T> rows;

            public BufferKeys(DynamicBuffer<T> rows) => this.rows = rows;
            public int Count => rows.Length;
            public GameplayMemoryKey KeyAt(int index) => rows[index].SortKey;
        }

        private static int Lower<T>(DynamicBuffer<T> rows, GameplayMemoryKey key)
            where T : unmanaged, IBufferElementData, IGameplayMemoryRow =>
            GameplayMemoryIndex.LowerBound(new BufferKeys<T>(rows), key);

        private static int Upper<T>(DynamicBuffer<T> rows, GameplayMemoryKey key)
            where T : unmanaged, IBufferElementData, IGameplayMemoryRow =>
            GameplayMemoryIndex.UpperBound(new BufferKeys<T>(rows), key);

        private static bool At<T>(DynamicBuffer<T> rows, int index, GameplayMemoryKey key)
            where T : unmanaged, IBufferElementData, IGameplayMemoryRow =>
            index < rows.Length && rows[index].SortKey.CompareTo(key) == 0;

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
            battleID = entities.HasComponent<BattleID>(battle) ? entities.GetComponentData<BattleID>(battle).Value : 0;
            registry = entities.HasComponent<BattleContentRegistry>(battle)
                ? entities.GetComponentData<BattleContentRegistry>(battle).BattleRegistryReference : default;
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
                var declaration = declarations[i];
                if (declaration.NameID == 0 || !declaration.Default.IsValid || declaration.KeyCapacity > MaximumKeys)
                    throw new ArgumentException("Invalid gameplay memory declaration.", nameof(declarations));
                for (int j = 0; j < i; j++)
                    if (declaration.NameID == declarations[j].NameID)
                        throw new ArgumentException("Duplicate gameplay memory variable.", nameof(declarations));
            }
            ulong id = Allocate(kind, ownerID, originID, 0);
            foreach (var declaration in declarations)
            {
                var row = new GameplayMemorySlot { ScopeID = id, Declaration = declaration };
                slots.Insert(Lower(slots, row.SortKey), row);
            }
            return id;
        }

        internal ulong CreateBaked(GameplayMemoryScopeKind kind, uint ownerID, ulong originID, int definitionIndex) =>
            Allocate(kind, ownerID, originID, checked(definitionIndex + 1));

        private ulong Allocate(GameplayMemoryScopeKind kind, uint ownerID, ulong originID, int schemaIndexPlusOne)
        {
            if (!IsCreated || kind > GameplayMemoryScopeKind.Action)
                throw new InvalidOperationException("Gameplay memory storage or scope kind is invalid.");
            var counter = entities.GetComponentData<GameplayMemoryCounter>(battle);
            ulong id = checked(++counter.LastID);
            scopes.Add(new GameplayMemoryScope
            {
                ID = id, Kind = kind, OwnerID = ownerID, OriginID = originID, SchemaIndexPlusOne = schemaIndexPlusOne,
            });
            entities.SetComponentData(battle, counter);
            return id;
        }

        private int FindScope(ulong scopeID)
        {
            if (!IsCreated || scopeID == 0)
                return -1;
            var key = new GameplayMemoryKey(scopeID);
            int index = Lower(scopes, key);
            return At(scopes, index, key) ? index : -1;
        }

        public bool TryGetScope(ulong scopeID, out GameplayMemoryScope scope)
        {
            int index = FindScope(scopeID);
            scope = index >= 0 ? scopes[index] : default;
            return index >= 0;
        }

        public bool TryGetProvider(ulong scopeID, GameplayMemoryScopeKind kind, out GameplayProvider provider)
        {
            provider = default;
            if (kind is not (GameplayMemoryScopeKind.Skill or GameplayMemoryScopeKind.Effect or GameplayMemoryScopeKind.Context)
                || !TryGetScope(scopeID, out var scope) || scope.Kind != kind)
                return false;
            provider = new GameplayProvider { ID = scope.ID, BattleID = battleID, Kind = scope.Kind, OwnerID = scope.OwnerID };
            return true;
        }

        public bool Bind(Entity accessor, uint alias, ulong scopeID, int registrationOrder = -1,
            GameplayMemoryAccess access = GameplayMemoryAccess.ReadWrite, GameplayMemoryScopeKind? expectedKind = null)
        {
            if (!TryGetScope(scopeID, out var scope) || scope.Retiring
                || scope.Kind is GameplayMemoryScopeKind.Behaviour or GameplayMemoryScopeKind.Action
                || (expectedKind.HasValue && scope.Kind != expectedKind.Value)
                || access > GameplayMemoryAccess.ReadOnly || alias == 0 || alias >= GameplayMemoryOperands.CausingAction
                || registrationOrder < -1 || registrationOrder == int.MaxValue
                || !BattlefieldQueries.Belongs(entities, accessor, battle)
                || !entities.HasComponent<CardRuntimeID>(accessor))
                return false;
            uint ownerID = entities.GetComponentData<CardRuntimeID>(accessor).Value;
            if (ownerID == 0 || (registrationOrder >= 0 && !BehaviourRegistration.TryFind(
                entities, accessor, registrationOrder, out _, out _)))
                return false;

            var binding = new GameplayMemoryBinding
            {
                OwnerID = ownerID, RegistrationID = registrationOrder + 1, Alias = alias, ScopeID = scopeID,
                ScopeKind = scope.Kind, Access = access,
            };
            var key = binding.SortKey;
            int index = Lower(bindings, key);
            if (At(bindings, index, key))
                return bindings[index].ScopeID == scopeID && bindings[index].Access == access;
            bindings.Insert(index, binding);
            return true;
        }

        public bool Unbind(Entity accessor, uint alias, int registrationOrder = -1)
        {
            if (!IsCreated || !BattlefieldQueries.Belongs(entities, accessor, battle)
                || !entities.HasComponent<CardRuntimeID>(accessor))
                return false;
            var key = new GameplayMemoryKey(entities.GetComponentData<CardRuntimeID>(accessor).Value, (uint)(registrationOrder + 1), alias);
            int index = Lower(bindings, key);
            if (!At(bindings, index, key))
                return false;
            bindings.RemoveAt(index);
            return true;
        }

        internal bool TryResolveBinding(uint ownerID, int registrationOrder, uint alias, bool writing,
            out GameplayMemoryScope scope)
        {
            scope = default;
            if (!IsCreated)
                return false;
            var key = new GameplayMemoryKey(ownerID, (uint)(registrationOrder + 1), alias);
            int index = Lower(bindings, key);
            if (!At(bindings, index, key))
            {
                key = new GameplayMemoryKey(ownerID, 0, alias);
                index = Lower(bindings, key);
                if (!At(bindings, index, key))
                    return false;
            }
            var binding = bindings[index];
            return (!writing || binding.Access == GameplayMemoryAccess.ReadWrite)
                && TryGetScope(binding.ScopeID, out scope) && scope.Kind == binding.ScopeKind;
        }

        public ulong ResolveBinding(uint ownerID, int registrationOrder, uint alias) =>
            TryResolveBinding(ownerID, registrationOrder, alias, false, out var scope) && !scope.Retiring ? scope.ID : 0;

        private bool TryDeclareAccess(ulong id, uint name, GameplayValueType type, bool keyed,
            out GameplayMemoryDeclaration declaration)
        {
            declaration = default;
            if (!TryGetScope(id, out var scope))
                return false;
            if (scope.SchemaIndexPlusOne != 0)
            {
                if (!registry.IsCreated || !FindBaked(ref BakedSchema(in scope), name, out declaration))
                    return false;
            }
            else
            {
                var key = new GameplayMemoryKey(id, name);
                int index = Lower(slots, key);
                if (!At(slots, index, key))
                    return false;
                declaration = slots[index].Declaration;
            }
            return declaration.Default.Type == type && keyed == (declaration.KeyCapacity != 0);
        }

        private ref BlobArray<GameplayMemoryDeclaration> BakedSchema(in GameplayMemoryScope scope)
        {
            int index = scope.SchemaIndexPlusOne - 1;
            switch (scope.Kind)
            {
                case GameplayMemoryScopeKind.Behaviour: return ref registry.Value.Behaviours[index].Memory;
                case GameplayMemoryScopeKind.Character: return ref registry.Value.Characters[index].Memory;
                case GameplayMemoryScopeKind.Skill: return ref registry.Value.Skills[index].Memory;
                case GameplayMemoryScopeKind.Effect: return ref registry.Value.Effects[index].Memory;
                case GameplayMemoryScopeKind.Action: return ref registry.Value.AbilityPrograms[index].ActionMemory;
                default: throw new InvalidOperationException($"No baked memory schema for {scope.Kind}.");
            }
        }

        private static bool FindBaked(ref BlobArray<GameplayMemoryDeclaration> declarations, uint name,
            out GameplayMemoryDeclaration declaration)
        {
            int first = 0;
            int last = declarations.Length - 1;
            while (first <= last)
            {
                int mid = first + ((last - first) >> 1);
                var candidate = declarations[mid];
                if (candidate.NameID == name)
                {
                    declaration = candidate;
                    return true;
                }
                if (candidate.NameID < name)
                    first = mid + 1;
                else
                    last = mid - 1;
            }
            declaration = default;
            return false;
        }

        public bool TryRead(ulong scope, uint name, GameplayValueType type, uint key, bool keyed,
            out GameplayValue value, out bool exists)
        {
            value = default;
            exists = false;
            if (keyed != (key != 0) || !TryDeclareAccess(scope, name, type, keyed, out var declaration))
                return false;
            var address = new GameplayMemoryKey(scope, name, key);
            int index = Lower(entries, address);
            exists = At(entries, index, address);
            value = exists ? entries[index].Value : declaration.Default;
            return true;
        }

        private bool CanWrite(ulong scope, uint name, GameplayValue value, uint key, bool keyed, out int index)
        {
            index = -1;
            if (!value.IsValid || keyed != (key != 0)
                || !TryDeclareAccess(scope, name, value.Type, keyed, out var declaration))
                return false;
            var address = new GameplayMemoryKey(scope, name, key);
            index = Lower(entries, address);
            return !keyed || At(entries, index, address)
                || Upper(entries, new GameplayMemoryKey(scope, name, uint.MaxValue))
                    - Lower(entries, new GameplayMemoryKey(scope, name)) < declaration.KeyCapacity;
        }

        public bool TryWrite(ulong scope, uint name, GameplayValue value, uint key, bool keyed)
        {
            if (!CanWrite(scope, name, value, key, keyed, out int index))
                return false;
            Write(scope, name, value, key, index);
            return true;
        }

        private void Write(ulong scope, uint name, GameplayValue value, uint key, int index)
        {
            var entry = new GameplayMemoryEntry { ScopeID = scope, NameID = name, Key = key, Value = value };
            if (At(entries, index, entry.SortKey))
                entries[index] = entry;
            else
                entries.Insert(index, entry);
        }

        public bool TryWriteRecord(ulong scope, uint key, ReadOnlySpan<GameplayMemoryFieldValue> fields)
        {
            if (fields.Length == 0)
                return false;
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                if (!CanWrite(scope, field.NameID, field.Value, key, true, out _))
                    return false;
                for (int j = 0; j < i; j++)
                    if (fields[j].NameID == field.NameID)
                        return false;
            }
            foreach (var field in fields)
                Write(scope, field.NameID, field.Value, key, Lower(entries, new GameplayMemoryKey(scope, field.NameID, key)));
            return true;
        }

        public bool Reset(ulong scope, uint name, GameplayValueType type, uint key, bool keyed)
        {
            if (keyed != (key != 0) || !TryDeclareAccess(scope, name, type, keyed, out _))
                return false;
            var address = new GameplayMemoryKey(scope, name, key);
            int index = Lower(entries, address);
            if (At(entries, index, address))
                entries.RemoveAt(index);
            return true;
        }

        public bool ClearKeys(ulong scope, uint name, GameplayValueType type)
        {
            if (!TryDeclareAccess(scope, name, type, true, out _))
                return false;
            int first = Lower(entries, new GameplayMemoryKey(scope, name));
            int last = Upper(entries, new GameplayMemoryKey(scope, name, uint.MaxValue));
            if (last != first)
                entries.RemoveRange(first, last - first);
            return true;
        }

        public bool TryNextKey(ulong scope, uint name, GameplayValueType type, uint after, out uint next)
        {
            next = 0;
            if (!TryDeclareAccess(scope, name, type, true, out _))
                return false;
            int index = Upper(entries, new GameplayMemoryKey(scope, name, after));
            if (index < entries.Length)
            {
                var entry = entries[index];
                if (entry.ScopeID == scope && entry.NameID == name)
                    next = entry.Key;
            }
            return true;
        }

        // The skill gameplay system owns its zone transition. Its terminal event holds the
        // scope and its registrations until the event drain settles.
        public bool ExpireSkill(Entity skill)
        {
            if (!BattlefieldQueries.Belongs(entities, skill, battle)
                || !entities.HasComponent<CardMemoryScope>(skill))
                return false;
            var card = entities.GetComponentData<CardMemoryScope>(skill);
            if (!TryGetProvider(card.ID, GameplayMemoryScopeKind.Skill, out var provider)
                || !TryGetScope(card.ID, out var scope) || scope.Retiring)
                return false;
            var group = entities.GetComponentData<BattleEventGroupIDCounter>(battle);
            if (group.NextID == 0 || group.NextID == uint.MaxValue)
                return false;

            Retire(card.ID);
            BehaviourRegistration.RetireProvider(entities, skill, provider);
            entities.GetBuffer<BattleEvent>(battle).Add(new BattleEvent
            {
                Type = BattleEventType.SkillExpired,
                Scope = BattleEventScope.Global,
                Source = skill,
                Target = skill,
                Provider = provider,
                StructuralData = new EventStructuralData { GroupID = group.NextID++ },
            });
            entities.SetComponentData(battle, group);
            return true;
        }

        internal bool Retire(ulong id)
        {
            int index = FindScope(id);
            if (index < 0)
                return false;
            ref var scope = ref scopes.ElementAt(index);
            scope.Retiring = true;
            return true;
        }

        public bool DisposeScope(ulong id)
        {
            int index = FindScope(id);
            if (index < 0 || scopes[index].Kind is GameplayMemoryScopeKind.Effect or GameplayMemoryScopeKind.Skill)
                return false;
            if (scopes[index].Kind is not (GameplayMemoryScopeKind.Behaviour or GameplayMemoryScopeKind.Action))
                CompactBindings(id);
            RemoveScopeAt(index, id);
            return true;
        }

        private void RemoveScopeAt(int index, ulong id)
        {
            RemoveScopeRows(slots, id);
            RemoveScopeRows(entries, id);
            scopes.RemoveAt(index);
        }

        private void CompactBindings(ulong removedScope)
        {
            int retained = 0;
            for (int i = 0; i < bindings.Length; i++)
            {
                var binding = bindings[i];
                if (removedScope != 0 ? binding.ScopeID != removedScope : FindScope(binding.ScopeID) >= 0)
                    bindings[retained++] = binding;
            }
            bindings.ResizeUninitialized(retained);
        }

        private static void RemoveScopeRows<T>(DynamicBuffer<T> rows, ulong id)
            where T : unmanaged, IBufferElementData, IGameplayMemoryRow
        {
            int first = Lower(rows, new GameplayMemoryKey(id));
            int last = Upper(rows, new GameplayMemoryKey(id, uint.MaxValue, uint.MaxValue));
            if (first != last)
                rows.RemoveRange(first, last - first);
        }

        internal static void RemoveBehaviour(EntityManager entities, Entity battle, Entity owner,
            in BehaviourReference instance)
        {
            var store = new GameplayMemoryStore(entities, battle);
            if (!store.IsCreated)
                return;
            uint ownerID = entities.GetComponentData<CardRuntimeID>(owner).Value;
            uint registrationID = (uint)instance.RegistrationID;
            int first = Lower(store.bindings, new GameplayMemoryKey(ownerID, registrationID));
            int last = Upper(store.bindings, new GameplayMemoryKey(ownerID, registrationID, uint.MaxValue));
            if (first != last)
                store.bindings.RemoveRange(first, last - first);
            store.DisposeScope(instance.MemoryScope);
        }

        internal static void FinishRetiredScopes(EntityManager entities, Entity battle)
        {
            var store = new GameplayMemoryStore(entities, battle);
            if (!store.IsCreated)
                return;
            bool retiredProvider = false;
            for (int i = store.scopes.Length - 1; i >= 0; i--)
            {
                var scope = store.scopes[i];
                if (scope.Retiring || scope.Kind == GameplayMemoryScopeKind.Action)
                {
                    store.RemoveScopeAt(i, scope.ID);
                    retiredProvider |= scope.Retiring;
                }
            }
            if (retiredProvider)
                store.CompactBindings(0);
        }
    }
}
