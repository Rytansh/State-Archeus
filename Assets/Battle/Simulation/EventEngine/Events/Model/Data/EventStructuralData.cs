

namespace Archeus.Battle.Events.Context
{
    public struct EventStructuralData
{
    public const uint InvalidGroupID = 0;
    public const uint InvalidParentFrameID = 0;

    public uint GroupID;
    public ushort Generation;
    public uint ParentFrameID;
    // Enclosing frame used to recover live event metadata. CausalScope carries validity.
    public uint ValidityParentFrameID;

    public bool HasStructuralData => GroupID != InvalidGroupID;
}
}