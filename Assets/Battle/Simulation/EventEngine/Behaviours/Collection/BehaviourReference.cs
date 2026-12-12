using System.Collections.Generic;
using Unity.Entities;
using Archeus.Battle.VM.Execution;
using Unity.Collections;

namespace Archeus.Battle.Components.Stats
{
    public struct BehaviourReference : IBufferElementData
    {
        public int BehaviourIndex;
        public int RegistrationID;
        public uint Revision;
        public BehaviourActivation Activation;
        public BehaviourOrigin Origin;
        public GameplayProvider Provider;
        public ulong MemoryScope;
    }

    public struct BehaviourRegistrationCounter : IComponentData
    {
        public int LastID;
    }

    // Numeric state slots are retained for compatibility with the existing ability programs.
    public struct BehaviourRuntimeState : IBufferElementData
    {
        public FixedList64Bytes<float> Memory;
    }
}
