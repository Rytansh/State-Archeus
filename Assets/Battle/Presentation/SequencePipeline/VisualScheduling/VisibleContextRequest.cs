using System.Collections.Generic;
using Archeus.Battle.Scheduling;

namespace Archeus.Battle.Presentation.State
{
    public sealed class VisibleContextRequest
    {
        public ulong RequestID { get; }
        public ulong PlayerID { get; }

        public uint RecipientRuntimeID { get; }
        public uint CausingExecutionID { get; }

        public AttackingStageExecutionType Type { get; }

        public uint ChildContextID { get; internal set; }

        public VisibleContextRequest(SchedulerFactPayload fact)
        {
            RequestID = fact.ContextRequestID;
            PlayerID = fact.PlayerID;

            RecipientRuntimeID = fact.SourceRuntimeID;
            CausingExecutionID = fact.CausingExecutionID;

            Type = fact.ContextType;
        }

        public bool HasActivated => ChildContextID != 0;
    }
}
