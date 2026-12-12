using Archeus.Battle.Events.Payloads;
using Unity.Entities;

namespace Archeus.Battle.Components.Combat
{
    public struct Alive : IComponentData { }

    // Present on every character. Enabling the component commits death without a structural
    // change, so the event drain can keep its existing buffer and component lookups.
    public struct Dead : IComponentData, IEnableableComponent
    {
        public LifecyclePayload LastDeath;
        public FieldPosition PreviousPosition;
        public bool HadFieldPosition;
    }

    public struct BattleDeathCounter : IComponentData
    {
        public uint LastOrdinal;
    }
}
