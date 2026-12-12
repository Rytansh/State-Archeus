using System;

namespace Archeus.Battle.VM.Execution
{
    public readonly struct GameplayMemoryKey : IComparable<GameplayMemoryKey>
    {
        public readonly ulong Owner;
        public readonly uint Name;
        public readonly uint Key;

        public GameplayMemoryKey(ulong owner, uint name = 0, uint key = 0)
        {
            Owner = owner;
            Name = name;
            Key = key;
        }

        public int CompareTo(GameplayMemoryKey other)
        {
            int comparison = Owner.CompareTo(other.Owner);
            if (comparison == 0)
                comparison = Name.CompareTo(other.Name);
            return comparison != 0 ? comparison : Key.CompareTo(other.Key);
        }
    }

    public interface IGameplayMemoryKeyList
    {
        int Count { get; }
        GameplayMemoryKey KeyAt(int index);
    }

    public static class GameplayMemoryIndex
    {
        public static int LowerBound<T>(in T rows, GameplayMemoryKey key) where T : struct, IGameplayMemoryKeyList =>
            Bound(in rows, key, upper: false);

        public static int UpperBound<T>(in T rows, GameplayMemoryKey key) where T : struct, IGameplayMemoryKeyList =>
            Bound(in rows, key, upper: true);

        private static int Bound<T>(in T rows, GameplayMemoryKey key, bool upper) where T : struct, IGameplayMemoryKeyList
        {
            int first = 0;
            int last = rows.Count;
            while (first < last)
            {
                int middle = first + ((last - first) >> 1);
                int comparison = rows.KeyAt(middle).CompareTo(key);
                if (comparison < 0 || (upper && comparison == 0))
                    first = middle + 1;
                else
                    last = middle;
            }
            return first;
        }
    }
}
