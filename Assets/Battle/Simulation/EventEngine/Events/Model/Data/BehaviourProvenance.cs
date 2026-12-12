namespace Archeus.Battle.Events.Context
{
    /// <summary>The authored trigger and runtime registration that initiated a gameplay operation.</summary>
    public struct BehaviourProvenance
    {
        public ulong InstanceID;
        public uint DefinitionID;
        public int TriggerIndex;

        public bool IsSet => InstanceID != 0;
    }
}
