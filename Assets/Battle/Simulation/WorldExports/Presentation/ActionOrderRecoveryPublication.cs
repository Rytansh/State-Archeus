using System;
using System.Collections.Generic;
using Archeus.Battle.Presentation.State;
using Unity.Entities;

namespace Archeus.Battle.Scheduling
{
    /// <summary>
    /// Re-establishes the historical queue baseline after an explicit provisional-stage restore.
    /// This publishes presentation data only; it never activates or mutates gameplay contexts.
    /// </summary>
    public static class ActionOrderRecoveryPublication
    {
        public static void EmitRestoredHierarchy(EntityManager em, Entity battle)
        {
            if (!ActionQueueService.TryActive(em, battle, out Entity active, out var activeData)
                || activeData.ParentContext == Entity.Null)
                return; // Ordinary provisional stages will seed their queue at commit as before.

            var chain = new List<Entity>();
            var seen = new HashSet<Entity>();
            for (Entity cursor = active; cursor != Entity.Null;)
            {
                if (!seen.Add(cursor) || !ActionQueueService.Belongs(em, cursor, battle)
                    || !em.HasComponent<AttackingStageExecutionContext>(cursor)
                    || !em.HasBuffer<PlannedAction>(cursor))
                    throw new InvalidOperationException("Invalid restored execution context hierarchy.");
                var data = em.GetComponentData<AttackingStageExecutionContext>(cursor);
                if (data.Battle != battle || data.ExecutionStatus != (cursor == active
                    ? AttackingStageExecutionStatus.Active : AttackingStageExecutionStatus.Suspended))
                    throw new InvalidOperationException("Invalid restored context status.");
                chain.Add(cursor);
                cursor = data.ParentContext;
            }
            chain.Reverse();

            var root = em.GetComponentData<AttackingStageExecutionContext>(chain[0]);
            ActionOrderPublication.EmitContext(em, battle, SchedulerFactKind.ContextActivated, root);

            for (int i = 0; i < chain.Count; i++)
            {
                Entity current = chain[i];
                var data = em.GetComponentData<AttackingStageExecutionContext>(current);
                bool hasActiveChild = i + 1 < chain.Count;
                if (hasActiveChild)
                {
                    // Only suspended contexts need a committed attacking queue. The active
                    // Drawing/Planning context still uses the authoritative planning snapshot.
                    ActionOrderPublication.EmitContext(em, battle, SchedulerFactKind.QueueSeedStarted, data);
                    var queue = em.GetBuffer<PlannedAction>(current);
                    for (int j = 0; j < queue.Length; j++)
                        ActionOrderPublication.Emit(em, battle, SchedulerFactKind.QueueSeedItem, queue[j], position: j);

                    // The activated request has already left the authoritative pending-transition
                    // buffer. Its identity is retained on the restored child context instead.
                    var child = em.GetComponentData<AttackingStageExecutionContext>(chain[i + 1]);
                    if (child.OriginContextRequestID != 0)
                    {
                        ActionOrderPublication.EmitContextRequest(em, battle, SchedulerFactKind.ContextTransitionQueued,
                            new PendingContextTransition
                            {
                                RequestID = child.OriginContextRequestID,
                                CausingExecutionID = child.CausingExecutionID,
                                Parent = current,
                                Player = child.ActingPlayer,
                                Character = child.ActingCharacter,
                                Type = child.ExecutionType,
                            });
                    }
                }

                // Preserve the accepted request order (including any siblings still waiting).
                if (em.HasBuffer<PendingContextTransition>(battle))
                {
                    var requests = em.GetBuffer<PendingContextTransition>(battle);
                    for (int j = 0; j < requests.Length; j++)
                        if (requests[j].Parent == current)
                            ActionOrderPublication.EmitContextRequest(em, battle, SchedulerFactKind.ContextTransitionQueued, requests[j]);
                }

                if (hasActiveChild)
                {
                    var child = em.GetComponentData<AttackingStageExecutionContext>(chain[i + 1]);
                    ActionOrderPublication.EmitContext(em, battle, SchedulerFactKind.ContextSuspended, data);
                    ActionOrderPublication.EmitContext(em, battle, SchedulerFactKind.ContextActivated, child, child.OriginContextRequestID);
                }
            }
        }
    }
}
