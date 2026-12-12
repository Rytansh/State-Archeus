using Archeus.Battle.VM.Execution;
using Archeus.Battle.Buffers.VM;

namespace Archeus.Battle.Events.Context
{
    public struct AbilityExecutionContinuation
    {
        public AbilityExecutionFrame Frame;
        public BehaviourExecutionRequest Request;
        public EventEmissionContext BaseEmissionContext;
        public uint ParentFrameID;
        public bool Detached;
        public uint WaitingOperationID;
    }
}
