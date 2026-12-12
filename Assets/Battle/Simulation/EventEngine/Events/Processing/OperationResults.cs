using System;
using Unity.Collections;

namespace Archeus.Battle.Events.Context
{
    public struct OperationCommit
    {
        public float HealthRestored;
    }

    public struct OperationResults : IDisposable
    {
        private NativeParallelHashMap<ulong, OperationCommit> commits;

        public OperationResults(Allocator allocator) =>
            commits = new NativeParallelHashMap<ulong, OperationCommit>(64, allocator);

        public void Dispose() => commits.Dispose();

        public void Record(uint operation, uint target, float healthRestored = 0)
        {
            if (operation == 0)
                return;
            if (target != 0)
                commits[Key(operation, target)] = new OperationCommit { HealthRestored = healthRestored };
            ulong key = Key(operation, 0);
            commits.TryGetValue(key, out var total);
            total.HealthRestored += healthRestored;
            commits[key] = total;
        }

        // Zero selects the whole operation. Callers of target-specific instructions reject zero.
        public bool TryRead(uint operation, uint target, out OperationCommit commit)
        {
            if (operation == 0 || !commits.IsCreated)
            {
                commit = default;
                return false;
            }
            return commits.TryGetValue(Key(operation, target), out commit);
        }

        private static ulong Key(uint operation, uint target) => ((ulong)operation << 32) | target;
    }
}
