using System;
using System.Collections.Generic;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Presentation.State;

public sealed class VisibleActionContext
{
    public uint ContextID { get; }
    public uint ParentContextID { get; }

    public ulong PlayerID { get; }
    public uint ActingCharacterRuntimeID { get; }

    public AttackingStageExecutionType Type { get; }

    public AttackingStageExecutionStatus Status { get; internal set; }

    public bool HasQueueSeed { get; internal set; }

    public ActionOrderItem? Executing { get; internal set; }

    internal readonly List<ActionOrderItem> PendingActions = new();

    internal readonly List<VisibleContextRequest> ChildRequests = new();

    public IReadOnlyList<ActionOrderItem> Pending => PendingActions;

    public IReadOnlyList<VisibleContextRequest> PendingChildren => ChildRequests;

    public VisibleActionContext(SchedulerFactPayload fact)
    {
        ContextID = fact.ContextID;
        ParentContextID = fact.ParentContextID;

        PlayerID = fact.PlayerID;
        ActingCharacterRuntimeID = fact.SourceRuntimeID;

        Type = fact.ContextType;

        Status = AttackingStageExecutionStatus.Created;
    }
}
