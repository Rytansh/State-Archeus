using Unity.Entities;
using Archeus.Battle.VM.Execution;
using Archeus.Content.Lookup;
using Archeus.Battle.Data.VM;

namespace Archeus.Content.Blobs
{
    public struct AbilityProgram : IHasID
    {
        public uint ID;
        public BlobArray<GameplayMemoryDeclaration> InvocationMemory;
        public BlobArray<GameplayMemoryDeclaration> ActionMemory;

        public uint GetID() => ID;
        public BlobArray<AbilityInstruction> Instructions;
    }
}
