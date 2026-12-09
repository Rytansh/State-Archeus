using Unity.Entities;

/// <summary>
/// Player-owned authoritative membership: a card participates by occupying a field position.
/// Includes characters and skills; membership alone does not imply eligibility to act or be targeted.
/// </summary>
public struct BattleParticipant : IBufferElementData
{
    public Entity Card;
    public FieldPosition Position;
}
