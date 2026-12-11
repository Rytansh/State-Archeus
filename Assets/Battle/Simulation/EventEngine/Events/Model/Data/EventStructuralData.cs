

namespace Archeus.Battle.Events.Context
{
    public struct EventStructuralData
{
    public const uint InvalidGroupID = 0;
    public const uint InvalidParentFrameID = 0;

    public uint GroupID;
    public ushort Generation;
    public uint ParentFrameID;
    // Usually the emitting frame. A committed interruption retains provenance in ParentFrameID
    // and instead depends on the enclosing scope of the interrupted frame.
    public uint ValidityParentFrameID;

    public bool HasStructuralData => GroupID != InvalidGroupID;
}
}