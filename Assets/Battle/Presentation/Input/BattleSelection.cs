using Archeus.Battle.Components.Ownership;

namespace Archeus.Battle.Presentation.Input
{
    public enum BattleSelectionKind : byte
    {
        None,
        HandCard,
        FieldCharacter,
    }

    public readonly struct BattleSelection
    {
        public BattleSelectionKind Kind { get; }
        public uint RuntimeID { get; }
        public uint DefinitionID { get; }
        public BattleSide Side { get; }
        public RuntimeCardType CardType { get; }

        public bool IsNone => Kind == BattleSelectionKind.None;

        public BattleSelection(
            BattleSelectionKind kind,
            uint runtimeID,
            uint definitionID,
            BattleSide side,
            RuntimeCardType cardType
        )
        {
            Kind = kind;
            RuntimeID = runtimeID;
            DefinitionID = definitionID;
            Side = side;
            CardType = cardType;
        }
    }
}
