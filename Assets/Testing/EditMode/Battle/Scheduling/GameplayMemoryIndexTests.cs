using System;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class GameplayMemoryIndexTests
    {
        private readonly struct Rows : IGameplayMemoryKeyList
        {
            private readonly GameplayMemoryKey[] keys;

            public Rows(GameplayMemoryKey[] keys) => this.keys = keys;
            public int Count => keys.Length;
            public GameplayMemoryKey KeyAt(int index) => keys[index];
        }

        [TestCase(10)]
        [TestCase(100)]
        [TestCase(1000)]
        public void SearchSelectsTheSameValuesAsALinearScanAcrossUnrelatedScopes(int scopes)
        {
            const uint fields = 10;
            var data = new GameplayMemoryKey[scopes * fields];
            for (uint scope = 1; scope <= scopes; scope++)
                for (uint name = 1; name <= fields; name++)
                    data[(scope - 1) * fields + name - 1] = new GameplayMemoryKey(scope, name);

            var rows = new Rows(data);
            var random = new Random(37);
            for (int i = 0; i < 300; i++)
            {
                uint scope = (uint)random.Next(0, scopes + 2);
                uint field = (uint)random.Next(0, (int)fields + 2);
                var key = new GameplayMemoryKey(scope, field);
                int expected = Array.FindIndex(data, candidate => candidate.CompareTo(key) >= 0);
                Assert.That(GameplayMemoryIndex.LowerBound(rows, key), Is.EqualTo(expected < 0 ? data.Length : expected));
            }
        }

        [Test]
        public void UpperBoundStaysWithinFieldEvenAtLargestPossibleKey()
        {
            var rows = new Rows(new[]
            {
                new GameplayMemoryKey(21, 8, 1),
                new GameplayMemoryKey(21, 8, 9),
                new GameplayMemoryKey(21, 8, uint.MaxValue),
                new GameplayMemoryKey(21, 9, 1),
                new GameplayMemoryKey(22, 1, 1),
            });
            Assert.That(GameplayMemoryIndex.LowerBound(rows, new GameplayMemoryKey(21, 8)), Is.Zero);
            Assert.That(GameplayMemoryIndex.UpperBound(rows, new GameplayMemoryKey(21, 8, 9)), Is.EqualTo(2));
            Assert.That(GameplayMemoryIndex.UpperBound(rows, new GameplayMemoryKey(21, 8, uint.MaxValue)), Is.EqualTo(3));
            Assert.That(GameplayMemoryIndex.UpperBound(rows, new GameplayMemoryKey(21, uint.MaxValue, uint.MaxValue)),
                Is.EqualTo(4));
        }

        [TestCase("LoadMemory Origin Tally Float", false)]
        [TestCase("StoreMemory Origin Tally Float", true)]
        [TestCase("RemoveKey CausingAction Tally Float", true)]
        public void CompilerEnforcesReadOnlyContextualBindings(string code, bool rejected)
        {
            if (rejected)
                Assert.That(() => AbilityProgramCompiler.Compile(code, new()), Throws.TypeOf<FormatException>());
            else
                Assert.That(AbilityProgramCompiler.Compile(code, new()), Has.Count.EqualTo(1));
        }

        [Test]
        public void CrossSchemaNameCollisionsAreRejectedBeforeBaking()
        {
            const string first = "8FyCZSh6WV";
            const string second = "RYAfvp3eDn";
            Assert.That(StableHash32.HashFromString(first), Is.EqualTo(StableHash32.HashFromString(second)));
            var symbols = new GameplayMemorySymbols();
            symbols.Variable(first, "first definition");
            Assert.That(() => symbols.Variable(second, "second program"), Throws.TypeOf<FormatException>());
        }
    }
}
