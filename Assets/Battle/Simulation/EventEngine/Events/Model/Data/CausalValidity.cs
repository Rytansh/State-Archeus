using Unity.Entities;

namespace Archeus.Battle.Events.Context
{
    // A zero scope denotes an independent origin. Action and operation IDs have
    // distinct namespaces. These keys never refer to owners, targets or provenance.
    public struct CausalScope
    {
        public ulong Key;

        public static CausalScope Action(uint id) => new CausalScope { Key = (ulong)id << 1 };

        public static CausalScope Operation(uint id) =>
            new CausalScope { Key = id == 0 ? 0 : ((ulong)id << 1) | 1 };
    }

    public enum ValidityState : byte
    {
        Valid,
        Waiting,
        Invalid,
    }

    public struct CausalScopeRecord : IBufferElementData
    {
        public CausalScope Scope;
        public CausalScope Parent;
        public ValidityState State;
        public EventResolutionOutcome Outcome;
    }

    public static class CausalValidity
    {
        public static ValidityState State(
            EntityManager entities,
            Entity battle,
            CausalScope scope
        ) =>
            scope.Key != 0 && entities.HasBuffer<CausalScopeRecord>(battle)
                ? State(entities.GetBuffer<CausalScopeRecord>(battle, true), scope)
                : ValidityState.Valid;

        private static ValidityState State(
            DynamicBuffer<CausalScopeRecord> records,
            CausalScope scope
        )
        {
            bool waiting = false;
            int index;
            while ((index = Find(records, scope)) >= 0)
            {
                var record = records[index];
                if (record.State == ValidityState.Invalid)
                    return ValidityState.Invalid;
                waiting |= record.State == ValidityState.Waiting;
                scope = record.Parent;
            }
            return waiting ? ValidityState.Waiting : ValidityState.Valid;
        }

        internal static bool HasScope(
            DynamicBuffer<CausalScopeRecord> records,
            CausalScope scope
        ) => Find(records, scope) >= 0;

        internal static CausalScope Parent(
            DynamicBuffer<CausalScopeRecord> records,
            CausalScope scope
        )
        {
            int index = Find(records, scope);
            return index >= 0 ? records[index].Parent : default;
        }

        internal static bool OwnBoundaryPending(
            DynamicBuffer<CausalScopeRecord> records,
            CausalScope scope
        )
        {
            int index = Find(records, scope);
            return index >= 0 && records[index].State == ValidityState.Waiting;
        }

        internal static bool Begin(
            DynamicBuffer<CausalScopeRecord> records,
            CausalScope scope,
            CausalScope parent
        )
        {
            if (scope.Key == 0 || scope.Key == parent.Key)
                return false;
            int index = Search(records, scope);
            if (index >= 0)
                return false;
            // Only engine allocators create scopes, and they link to already issued parents.
            records.Insert(
                ~index,
                new CausalScopeRecord
                {
                    Scope = scope,
                    Parent = parent,
                    State = ValidityState.Waiting,
                }
            );
            return true;
        }

        internal static void Decide(
            DynamicBuffer<CausalScopeRecord> records,
            CausalScope scope,
            EventResolutionOutcome outcome
        )
        {
            int index = Find(records, scope);
            if (index < 0 || records[index].State != ValidityState.Waiting)
                return;
            var record = records[index];
            record.Outcome = outcome;
            record.State =
                outcome == EventResolutionOutcome.Pending
                    ? ValidityState.Valid
                    : ValidityState.Invalid;
            records[index] = record;
        }

        internal static bool SettleDrain(DynamicBuffer<CausalScopeRecord> records)
        {
            // Drains settle every live boundary. Preserve invalid identities for late work,
            // including descendants registered before the decision. Committed scopes can be forgotten.
            int retained = 0;
            for (int i = 0; i < records.Length; i++)
            {
                var record = records[i];
                var validity = State(records, record.Scope);
                if (validity == ValidityState.Waiting)
                    return false;
                if (validity != ValidityState.Invalid)
                    continue;
                if (record.State != ValidityState.Invalid)
                    record.Outcome = EventResolutionOutcome.Cancelled;
                record.State = ValidityState.Invalid;
                records[i] = record;
            }
            for (int i = 0; i < records.Length; i++)
            {
                var record = records[i];
                if (record.State != ValidityState.Invalid)
                    continue;
                record.Parent = default;
                records[retained++] = record;
            }
            records.ResizeUninitialized(retained);
            return true;
        }

        private static int Find(DynamicBuffer<CausalScopeRecord> records, CausalScope scope)
        {
            if (scope.Key == 0 || !records.IsCreated)
                return -1;
            return Search(records, scope);
        }

        // Keep live records and retained invalidations ordered by key. No iteration order
        // participates in arbitration or ID assignment.
        private static int Search(DynamicBuffer<CausalScopeRecord> records, CausalScope scope)
        {
            int low = 0;
            int high = records.Length - 1;
            while (low <= high)
            {
                int index = low + (high - low) / 2;
                ulong candidate = records[index].Scope.Key;
                if (candidate == scope.Key)
                    return index;
                if (candidate < scope.Key)
                    low = index + 1;
                else
                    high = index - 1;
            }
            return ~low;
        }
    }
}
