using System;
using System.Diagnostics;
using Archeus.Battle.VM.Execution;

internal static class MemoryLookupBenchmark
{
    private readonly struct Rows : IGameplayMemoryKeyList
    {
        private readonly GameplayMemoryKey[] keys;

        public Rows(GameplayMemoryKey[] keys) => this.keys = keys;
        public int Count => keys.Length;
        public GameplayMemoryKey KeyAt(int index) => keys[index];
    }

    private static int Linear(in Rows rows, GameplayMemoryKey key)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows.KeyAt(i).CompareTo(key) >= 0)
                return i;
        return rows.Count;
    }

    private static double Median(in Rows rows, GameplayMemoryKey[] keys, bool indexed)
    {
        var samples = new double[7];
        int checksum = 0;
        for (int run = -1; run < samples.Length; run++)
        {
            long start = Stopwatch.GetTimestamp();
            foreach (var key in keys)
                checksum += indexed ? GameplayMemoryIndex.LowerBound(rows, key) : Linear(in rows, key);
            if (run >= 0)
                samples[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        GC.KeepAlive(checksum);
        Array.Sort(samples);
        return samples[samples.Length / 2];
    }

    public static int Run()
    {
        const uint fields = 10;
        var random = new Random(329);
        Console.WriteLine("Rows    Queries  Linear median (ms)  Indexed median (ms)");
        foreach (int scopes in new[] { 10, 100, 1000 })
        {
            var data = new GameplayMemoryKey[scopes * fields];
            for (uint scope = 1; scope <= scopes; scope++)
                for (uint name = 1; name <= fields; name++)
                    data[(scope - 1) * fields + name - 1] = new GameplayMemoryKey(scope, name);
            var queries = new GameplayMemoryKey[20000];
            for (int i = 0; i < queries.Length; i++)
                queries[i] = new GameplayMemoryKey((uint)random.Next(1, scopes + 1), (uint)random.Next(1, (int)fields + 1));
            var rows = new Rows(data);
            foreach (var key in queries)
                if (Linear(in rows, key) != GameplayMemoryIndex.LowerBound(rows, key))
                    return 1;
            Console.WriteLine($"{rows.Count,5} {queries.Length,9} {Median(in rows, queries, false),19:F3} {Median(in rows, queries, true),20:F3}");
        }
        return 0;
    }
}
