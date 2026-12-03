using Archeus.Battle.Presentation.State;
using Unity.Entities;

namespace Archeus.Battle.Components.Presentation
{
    public struct PresentationPhaseBoundary : IComponentData
    {
        public ulong Sequence;

        public BattleVisibleState VisibleState;
    }
}
