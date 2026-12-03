using Unity.Entities;

namespace Archeus.Battle.Presentation.State
{
    public struct BattleVisibleState : IComponentData
    {
        public BattlePresentationState State;

        public uint ActiveContextID;
        public uint PhaseEpoch;
    }
}
