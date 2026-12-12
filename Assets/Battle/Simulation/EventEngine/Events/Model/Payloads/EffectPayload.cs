namespace Archeus.Battle.Events.Payloads
{
    public struct EffectPayload
    {
        public int EffectIndex;
        public ulong InstanceID;
        public float Strength;
        public bool IsPermanent;
        public int Duration;
    }
}
