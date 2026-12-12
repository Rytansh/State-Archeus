using System;
using System.Collections.Generic;
using Archeus.Battle.Data.VM;

// Shared by the compiler and registry baker. A runtime hash is accepted only after its
// authored spelling has been checked against every other spelling in that namespace.
public sealed class GameplayMemorySymbols
{
    private readonly Dictionary<uint, string> variables = new();
    private readonly Dictionary<uint, string> bindings = new();

    public uint Variable(string name, string location)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0)
            throw new FormatException($"{location}: memory variables require a single-token name.");
        uint id = StableHash32.HashFromString(name);
        if (id == 0)
            throw new FormatException($"{location}: reserved memory identifier '{name}'.");
        return Check(variables, id, name, location);
    }

    public uint Binding(string name, string location)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new FormatException($"{location}: a memory binding name is required.");
        return Check(bindings, GameplayMemoryOperands.Binding(name), name, location);
    }

    private static uint Check(Dictionary<uint, string> names, uint id, string name, string location)
    {
        if (names.TryGetValue(id, out string existing) && !string.Equals(name, existing, StringComparison.Ordinal))
            throw new FormatException($"{location}: '{name}' collides with '{existing}' as a memory identifier.");
        names[id] = name;
        return id;
    }
}
