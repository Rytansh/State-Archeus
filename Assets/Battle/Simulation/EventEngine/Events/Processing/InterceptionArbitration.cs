using System.Collections.Generic;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Stats;
using Archeus.Battle.VM;
using Archeus.Battle.VM.Execution;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Systems.Events
{
    public partial struct BattleEventProcessingSystem
    {
        private struct Candidate
        {
            public BehaviourExecutionRequest Behaviour;
            public int FrameIndex;
            public int ArmedIndex; // -1 for authored triggers
        }

        private struct InitiativeOrder : IComparer<Candidate>
        {
            public int Compare(Candidate x, Candidate y)
            {
                var a = x.Behaviour;
                var b = y.Behaviour;
                int order = InterceptionPolicy.CompareCandidates(
                    a.Initiative,
                    a.OwnerRuntimeID,
                    a.RegistrationIndex,
                    a.TriggerIndex,
                    b.Initiative,
                    b.OwnerRuntimeID,
                    b.RegistrationIndex,
                    b.TriggerIndex
                );
                // One trigger can match several targets of the same operation. Frames are
                // seeded in reverse emission order to preserve the scheduler's LIFO order.
                return order != 0 ? order : y.FrameIndex.CompareTo(x.FrameIndex);
            }
        }

        private void Arbitrate(
            ref SystemState state,
            ref BattleContext ctx,
            ref NativeList<EventFrame> frames,
            int first,
            ref int executions
        )
        {
            var entry = frames[first];
            var scope = InterceptionPolicy.Scope(entry.Event.Type);
            using var candidates = new NativeList<Candidate>(Allocator.Temp);
            using var armed = new NativeList<ActionControlRequest>(Allocator.Temp);
            var requests = new NativeList<BehaviourExecutionRequest>(Allocator.Temp);
            // A VM instruction can emit multiple targeted requests with one OperationID.
            // Decide the whole batch before any target can consume RNG or take damage.
            for (int i = frames.Length - 1; i >= 0; i--)
            {
                var frame = frames[i];
                if (
                    i != first
                    && !(
                        scope == InterruptionScope.Operation
                        && entry.Event.ExecutionData.HasOperation
                        && frame.Phase == BattleEventPhase.Interception
                        && InterceptionPolicy.Scope(frame.Event.Type) == InterruptionScope.Operation
                        && frame.Event.ExecutionData.OperationID
                            == entry.Event.ExecutionData.OperationID
                    )
                )
                    continue;
                requests.Clear();
                CollectRequests(
                    ref state,
                    ref ctx,
                    frame.Event,
                    frame.ID,
                    BattleEventPhase.Interception,
                    ref requests
                );
                for (int j = 0; j < requests.Length; j++)
                    candidates.Add(
                        new Candidate
                        {
                            Behaviour = requests[j],
                            FrameIndex = i,
                            ArmedIndex = -1,
                        }
                    );
                frame.Phase = BattleEventPhase.PreResolution;
                frames[i] = frame;
            }
            requests.Dispose();
            if (scope == InterruptionScope.Action)
                CollectArmed(ref ctx, entry, first, candidates, armed);
            candidates.Sort(new InitiativeOrder());

            for (int i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i];
                if (++executions > MAX_EXECUTIONS)
                {
                    ActionQueueService.Fail(
                        ctx.Entities,
                        ctx.Battle,
                        SchedulerFailure.EventEngineUnsettled
                    );
                    return;
                }
                var frame = frames[candidate.FrameIndex];
                var behaviour = candidate.Behaviour;
                var origin = new InterceptionOrigin
                {
                    InterruptedFrameID = frame.ID,
                    OwnerRuntimeID = behaviour.OwnerRuntimeID,
                    RegistrationIndex = behaviour.RegistrationIndex,
                    TriggerIndex = behaviour.TriggerIndex,
                    ResponseTriggerIndex = -1,
                };
                ActionControlRequest decision = default;
                if (candidate.ArmedIndex >= 0)
                    decision = armed[candidate.ArmedIndex];
                else
                {
                    var status = EvaluateCandidate(
                        behaviour,
                        ref ctx,
                        ref frame,
                        scope,
                        ref origin,
                        out decision
                    );
                    if (status == AbilityExecutionStatus.Aborted)
                    {
                        ActionQueueService.Fail(
                            ctx.Entities,
                            ctx.Battle,
                            SchedulerFailure.EventEngineUnsettled
                        );
                        return;
                    }
                    if (status != AbilityExecutionStatus.InterceptionRequested)
                        continue;
                }
                if (
                    decision.Kind != ActionControlKind.CancelCurrent
                    && frame.Event.StructuralData.Generation == ushort.MaxValue
                )
                {
                    ActionQueueService.Fail(
                        ctx.Entities,
                        ctx.Battle,
                        SchedulerFailure.EventEngineUnsettled
                    );
                    return;
                }
                if (scope == InterruptionScope.Action)
                {
                    decision.FrameID = frame.ID;
                    decision.ContextID = frame.Event.ActionData.ContextID;
                    decision.ExecutionID = frame.Event.ActionData.ActionExecutionID;
                    decision.Action.Interception = origin;
                    if (!ActionControlProcessor.TryIntercept(ctx.Entities, ctx.Battle, decision))
                        continue;
                }
                bool cancelled = decision.Kind == ActionControlKind.CancelCurrent;
                CancelScope(
                    ref ctx,
                    ref frames,
                    candidate.FrameIndex,
                    scope,
                    cancelled
                        ? EventResolutionOutcome.Cancelled
                        : EventResolutionOutcome.Interrupted
                );
                if (!cancelled)
                    PublishInterruption(ref ctx, in frames, frame, scope, behaviour.Owner, origin);
                return;
            }

            // Armed non-exclusive controls (e.g. ExtraTurn) belong to the permitted attempt.
            foreach (var control in armed)
                if (!AbilityOpcodeSemantics.IsCurrentControl(control.Kind))
                    ActionControlProcessor.Enqueue(ctx.Entities, ctx.Battle, control, out _);
        }

        private AbilityExecutionStatus EvaluateCandidate(
            BehaviourExecutionRequest behaviour,
            ref BattleContext ctx,
            ref EventFrame frame,
            InterruptionScope scope,
            ref InterceptionOrigin origin,
            out ActionControlRequest decision
        )
        {
            decision = default;
            if (!behaviourStateLookup.HasBuffer(behaviour.Owner))
                return AbilityExecutionStatus.Completed;
            var states = behaviourStateLookup[behaviour.Owner];
            if ((uint)behaviour.RegistrationIndex >= (uint)states.Length)
                return AbilityExecutionStatus.Completed;
            origin.BehaviourID = ctx.BattleRegistryReference
                .Value
                .Behaviours[behaviour.BehaviourIndex]
                .ID;
            var result = BehaviourExecutor.Execute(
                behaviour,
                ref frame.Event,
                ref ctx,
                states,
                out _
            );
            if (result.Status != AbilityExecutionStatus.InterceptionRequested)
                return result.Status;
            if (
                result.Decision.Opcode == AbilityOpcode.RequestActionControl
                && scope != InterruptionScope.Action
            )
                return AbilityExecutionStatus.Completed;
            decision.Kind =
                result.Decision.Opcode == AbilityOpcode.TryInterrupt
                    ? ActionControlKind.InterruptCurrent
                    : (ActionControlKind)result.Decision.A;
            decision.Action = new PlannedAction
            {
                Source = behaviour.Owner,
                PrimaryTarget = frame.Event.Target,
                CharacterAction = (CharacterActionType)result.Decision.B,
            };
            if (decision.Kind == ActionControlKind.ReplaceCurrent)
                ActionQueueService.SelectAutomaticDefinition(ctx.Entities, ref decision.Action);
            return AbilityExecutionStatus.InterceptionRequested;
        }

        private static void CollectArmed(
            ref BattleContext ctx,
            EventFrame frame,
            int frameIndex,
            NativeList<Candidate> candidates,
            NativeList<ActionControlRequest> armed
        )
        {
            if (!ctx.Entities.HasBuffer<ArmedActionControl>(ctx.Battle))
                return;
            var buffer = ctx.Entities.GetBuffer<ArmedActionControl>(ctx.Battle);
            for (int i = 0; i < buffer.Length; )
            {
                var request = buffer[i].Request;
                if (
                    request.ContextID != frame.Event.ActionData.ContextID
                    || (
                        request.ExecutionID != 0
                        && request.ExecutionID != frame.Event.ActionData.ActionExecutionID
                    )
                )
                {
                    i++;
                    continue;
                }
                buffer.RemoveAt(i);
                request.FrameID = frame.ID;
                request.ExecutionID = frame.Event.ActionData.ActionExecutionID;
                int ordinal = armed.Length;
                armed.Add(request);
                Entity owner = request.Action.Source;
                if (
                    !AbilityOpcodeSemantics.IsCurrentControl(request.Kind)
                    || !ActionQueueService.Belongs(ctx.Entities, owner, ctx.Battle)
                    || !ctx.CardRuntimeIDLookup.HasComponent(owner)
                )
                    continue;
                candidates.Add(
                    new Candidate
                    {
                        FrameIndex = frameIndex,
                        ArmedIndex = ordinal,
                        Behaviour = new BehaviourExecutionRequest
                        {
                            Owner = owner,
                            OwnerRuntimeID = ctx.CardRuntimeIDLookup[owner].Value,
                            Initiative = ctx.StatsLookup.HasComponent(owner)
                                ? StatResolver.Resolve(owner, StatType.Initiative, ref ctx)
                                : 0f,
                            RegistrationIndex = int.MaxValue,
                            TriggerIndex = ordinal,
                        },
                    }
                );
            }
        }

        // Dependent frames may already be in the same input batch. Redirect just their
        // first runnable step to the authorizing frame, irrespective of buffer order or owner.
        private int FindRequiredBoundary(in NativeList<EventFrame> frames, int index)
        {
            int boundary = -1;
            while (index >= 0)
            {
                var frame = frames[index];
                if (
                    frame.Completed
                    || frame.PhaseStarted
                    || frame.Phase is BattleEventPhase.Resolution or BattleEventPhase.PostResolution
                )
                    break;
                if (frame.Phase == BattleEventPhase.Interception)
                    boundary = index;
                var evt = frame.Event;
                if (evt.ActionData.HasActionContext || evt.ExecutionData.HasOperation)
                {
                    for (int i = frames.Length - 1; i >= 0; i--)
                    {
                        var gate = frames[i];
                        if (gate.Completed || gate.Phase != BattleEventPhase.Interception)
                            continue;
                        if (InterceptionPolicy.Scope(gate.Event.Type) == InterruptionScope.Action)
                        {
                            if (
                                evt.ActionData.HasActionContext
                                && gate.Event.ActionData.ActionExecutionID
                                    == evt.ActionData.ActionExecutionID
                            )
                                return i;
                        }
                        else if (
                            evt.ExecutionData.HasOperation
                            && gate.Event.ExecutionData.OperationID == evt.ExecutionData.OperationID
                        )
                            boundary = i;
                    }
                }
                int parent = FindFrameIndexByID(
                    in frames,
                    evt.StructuralData.ValidityParentFrameID
                );
                if (parent >= index)
                    break;
                index = parent;
            }
            return boundary;
        }

        private void CancelScope(
            ref BattleContext ctx,
            ref NativeList<EventFrame> frames,
            int index,
            InterruptionScope scope,
            EventResolutionOutcome terminal
        )
        {
            var root = frames[index];
            // Parents precede their emitted children in this list. Current producers cannot
            // emit dependent work before the gate; also settle any co-scheduled scope members.
            for (int i = 0; i < frames.Length; i++)
            {
                ref var member = ref frames.ElementAt(i);
                if (member.Completed)
                    continue;
                bool sameScope =
                    scope == InterruptionScope.Action
                        ? member.Event.ActionData.ActionExecutionID
                            == root.Event.ActionData.ActionExecutionID
                        : root.Event.ExecutionData.HasOperation
                            && member.Event.ExecutionData.OperationID
                                == root.Event.ExecutionData.OperationID;
                if (!sameScope && i != index)
                {
                    int parent = FindFrameIndexByID(
                        in frames,
                        member.Event.StructuralData.ValidityParentFrameID
                    );
                    if (parent < 0 || !frames[parent].Invalidated)
                        continue;
                }
                if (member.Event.ExecutionData.HasOperation)
                    ctx.CancelledOperations.Add(member.Event.ExecutionData.OperationID);
                member.Outcome = terminal;
                member.Completed = true;
                ActionControlProcessor.RejectDependentRequests(
                    ctx.Entities,
                    ctx.Battle,
                    member.ID,
                    scope == InterruptionScope.Action ? root.Event.ActionData.ActionExecutionID : 0
                );
            }
        }

        private void PublishInterruption(
            ref BattleContext ctx,
            in NativeList<EventFrame> frames,
            EventFrame frame,
            InterruptionScope scope,
            Entity interrupter,
            InterceptionOrigin origin
        )
        {
            var evt = frame.Event;
            var action = evt.ActionData;
            int state = ActionResolution.Find(ctx.ActionExecutionStates, action.ActionExecutionID);
            int parent = FindFrameIndexByID(in frames, evt.StructuralData.ValidityParentFrameID);
            var outerOperation = parent >= 0 ? frames[parent].Event.ExecutionData : default;
            var outerAction = parent >= 0 ? frames[parent].Event.ActionData : default;
            if (parent < 0 && scope == InterruptionScope.Operation)
            {
                outerAction = action;
                outerAction.ActionResultGroupIndex = EventActionData.NoActionResultGroup;
                outerAction.HitIndex = EventActionData.NoHit;
            }
            BattleEventEmitter.EmitInterruptionOutcome(
                new BattleEvent
                {
                    Type = BattleEventType.InterruptionOccurred,
                    Scope = BattleEventScope.Global,
                    Source = interrupter,
                    Target = evt.Target,
                    Payload = new EventPayload
                    {
                        Interruption = new InterruptionPayload
                        {
                            Origin = origin,
                            InterruptedType = evt.Type,
                            OperationID = evt.ExecutionData.OperationID,
                            OriginalAction = action,
                            OriginalSource = evt.Source,
                            OriginalActionSource =
                                state >= 0 ? ctx.ActionExecutionStates[state].Source : Entity.Null,
                            OriginalActionTarget =
                                state >= 0
                                    ? ctx.ActionExecutionStates[state].PrimaryTarget
                                    : Entity.Null,
                        },
                    },
                },
                ref ctx.ChainedEventQueue,
                in frame,
                outerAction,
                outerOperation
            );
        }
    }
}
