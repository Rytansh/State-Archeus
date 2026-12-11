using Archeus.Battle.Components.Core;
using Unity.Entities;
using Archeus.Battle.Events.Context;

namespace Archeus.Battle.Runtime
{
    public static class OperationIDAllocator
    {
        internal static uint Allocate(RefRW<BattleOperationIDCounter> counter,
            DynamicBuffer<CausalScopeRecord> records, ref CausalScope scope)
        {
            uint id = counter.ValueRO.NextID;
            if (id == 0 || id == uint.MaxValue) return 0;
            var operation = CausalScope.Operation(id);
            if (!CausalValidity.Begin(records, operation, scope)) return 0;
            scope = operation;

            counter.ValueRW.NextID++;

            return id;
        }
    }
}
