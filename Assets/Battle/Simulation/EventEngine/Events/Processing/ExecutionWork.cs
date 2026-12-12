using System;
using Unity.Collections;

namespace Archeus.Battle.Events.Context
{
    // Derived for one drain. Inline requests and VMs keep their frame open, while a detached
    // continuation owns a boundary lease of its own. The scheduler promotes chained events
    // before querying settlement, so unpublished frames do not need a second counter.
    public struct ExecutionWork : IDisposable
    {
        private enum Kind : uint { Boundary, Operation, Death }
        private NativeParallelHashMap<ulong, int> counts;

        public ExecutionWork(Allocator allocator) =>
            counts = new NativeParallelHashMap<ulong, int>(64, allocator);

        public void Dispose() => counts.Dispose();

        public bool HasBoundary(uint id) => Has(Kind.Boundary, id);
        public bool HasOperation(uint id) => Has(Kind.Operation, id);
        public bool HasDeath(uint id) => Has(Kind.Death, id);

        public void AddFrame(in EventExecutionData data) => Frame(in data, 1);
        public void RemoveFrame(in EventExecutionData data) => Frame(in data, -1);
        public void AddDetached(uint boundary) => Change(Kind.Boundary, boundary, 1);
        public void RemoveDetached(uint boundary) => Change(Kind.Boundary, boundary, -1);
        public void AddDeath(uint boundary) => Change(Kind.Death, boundary, 1);
        public void RemoveDeath(uint boundary) => Change(Kind.Death, boundary, -1);

        private void Frame(in EventExecutionData data, int delta)
        {
            Change(Kind.Boundary, data.BoundaryID, delta);
            Change(Kind.Operation, data.OperationID, delta);
            if (data.SettlesOperationID != data.OperationID)
                Change(Kind.Operation, data.SettlesOperationID, delta);
        }

        private bool Has(Kind kind, uint id) => id != 0 && counts.ContainsKey(Key(kind, id));

        private void Change(Kind kind, uint id, int delta)
        {
            if (id == 0)
                return;
            ulong key = Key(kind, id);
            counts.TryGetValue(key, out int oldCount);
            int count = oldCount + delta;
            if (count < 0)
                throw new InvalidOperationException($"Execution work underflow for {kind} {id}.");
            if (count == 0)
                counts.Remove(key);
            else
                counts[key] = count;
        }

        private static ulong Key(Kind kind, uint id) => ((ulong)kind << 32) | id;
    }
}
