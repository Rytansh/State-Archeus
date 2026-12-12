using Unity.Entities;
using Archeus.Battle.VM.Execution;

namespace Archeus.Battle.Buffers.Events
{
    public struct ActiveEffect : IBufferElementData
    {
        public int EffectIndex;
        public GameplayProvider Provider;
        public ulong InstanceID => Provider.ID;
        public Entity Source;
        public float Strength;
        public int RemainingDuration;
        public bool IsPermanent;
        public int Stacks;
    }
}

