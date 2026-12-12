using Archeus.Battle.Components.Ownership;

namespace Archeus.Battle.Events.Payloads
{
    public struct FlowPayload
    {
        public int Turn;
        public BattleSide TurnSide;
        public bool HasTurn;
    }
}
