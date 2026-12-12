using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Presentation.Factory;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Runtime;
using Archeus.Battle.VM.Execution;
using Archeus.Content.Registries;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Systems.Events
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(BattleSimulationGroup))]
    [UpdateAfter(typeof(TurnFlowGroup))]
    public partial struct BattleEventProcessingSystem : ISystem
    {
        private const int MAX_EXECUTIONS = 10000;

        private ComponentLookup<CharacterRuntimeStatBaseline> characterStatsLookup;
        private ComponentLookup<CurrentHealth> characterHPLookup;
        private ComponentLookup<BattleRNG> battleRNGLookup;
        private ComponentLookup<CardRuntimeID> cardRuntimeIDLookup;

        private BufferLookup<BehaviourRuntimeState> behaviourStateLookup;
        private BufferLookup<ActiveEffect> activeEffectsLookup;

        private ComponentLookup<BattleSideAssignment> teamLookup;

        public void OnCreate(ref SystemState state)
        {
            characterStatsLookup = state.GetComponentLookup<CharacterRuntimeStatBaseline>(true);
            characterHPLookup = state.GetComponentLookup<CurrentHealth>();
            battleRNGLookup = state.GetComponentLookup<BattleRNG>();
            cardRuntimeIDLookup = state.GetComponentLookup<CardRuntimeID>(true);
            behaviourStateLookup = state.GetBufferLookup<BehaviourRuntimeState>();
            activeEffectsLookup = state.GetBufferLookup<ActiveEffect>();
            teamLookup = state.GetComponentLookup<BattleSideAssignment>();
        }

        public void OnUpdate(ref SystemState state)
        {
            characterStatsLookup.Update(ref state);
            characterHPLookup.Update(ref state);
            battleRNGLookup.Update(ref state);
            cardRuntimeIDLookup.Update(ref state);
            behaviourStateLookup.Update(ref state);
            activeEffectsLookup.Update(ref state);
            teamLookup.Update(ref state);

            foreach (
                var (
                    mainEventQueue,
                    chainedEventQueue,
                    executionRequestQueue,
                    frameIDCounter,
                    battle
                ) in SystemAPI
                    .Query<
                        DynamicBuffer<BattleEvent>,
                        DynamicBuffer<ChainedBattleEvent>,
                        DynamicBuffer<BehaviourExecutionRequest>,
                        RefRW<BattleEventFrameIDCounter>
                    >()
                    .WithAll<BattleTag>()
                    .WithEntityAccess()
            )
            {
                if (
                    state.EntityManager.HasComponent<ActionSchedulerState>(battle)
                    && !ActionQueueService.Healthy(state.EntityManager, battle)
                )
                    continue;
                if (
                    mainEventQueue.Length == 0
                    && chainedEventQueue.Length == 0
                    && executionRequestQueue.Length == 0
                    && !ActionQueueService.HasPendingFrameControls(state.EntityManager, battle)
                )
                    continue;
                if (!SystemAPI.HasComponent<BattleContentRegistry>(battle))
                {
                    Logging.Warn(LogCategory.System, "Missing Battle Content registry.");
                    continue;
                }
                if (!SystemAPI.HasBuffer<PresentationFact>(battle))
                {
                    Logging.Warn(LogCategory.System, "Missing Presentation Fact buffer.");
                    continue;
                }

                if (!SystemAPI.HasComponent<PresentationSequenceCounter>(battle))
                {
                    Logging.Warn(LogCategory.System, "Missing Presentation Sequence Counter.");
                    continue;
                }

                if (!SystemAPI.HasComponent<BattleID>(battle))
                {
                    Logging.Warn(LogCategory.System, "Missing Battle ID.");
                    continue;
                }

                BlobAssetReference<ContentBlobRegistry> battleRegistryReference = SystemAPI
                    .GetComponent<BattleContentRegistry>(battle)
                    .BattleRegistryReference;
                DynamicBuffer<PresentationFact> presentationFactQueue =
                    SystemAPI.GetBuffer<PresentationFact>(battle);
                DynamicBuffer<ActionExecutionState> actionExecutionStates =
                    SystemAPI.GetBuffer<ActionExecutionState>(battle);
                RefRW<PresentationSequenceCounter> presentationSequenceCounter =
                    SystemAPI.GetComponentRW<PresentationSequenceCounter>(battle);
                RefRW<BattleOperationIDCounter> operationCounter =
                    SystemAPI.GetComponentRW<BattleOperationIDCounter>(battle);

                ulong battleID = SystemAPI.GetComponent<BattleID>(battle).Value;

                BattleContext ctx = new BattleContext
                {
                    Entities = state.EntityManager,
                    ExecutionRequests = executionRequestQueue,
                    Battle = battle,
                    BattleID = battleID,

                    ChainedEventQueue = chainedEventQueue,
                    ActionExecutionStates = actionExecutionStates,
                    OperationCounter = operationCounter,
                    CausalScopes = state.EntityManager.GetBuffer<CausalScopeRecord>(battle),

                    PresentationFactQueue = presentationFactQueue,
                    PresentationSequenceCounter = presentationSequenceCounter,

                    StatsLookup = characterStatsLookup,
                    HealthLookup = characterHPLookup,
                    RNGLookup = battleRNGLookup,

                    CardRuntimeIDLookup = cardRuntimeIDLookup,
                    EffectLookup = activeEffectsLookup,

                    TeamLookup = teamLookup,

                    BattleRegistryReference = battleRegistryReference,
                };

                NativeList<EventFrame> eventFrames = new NativeList<EventFrame>(64, Allocator.Temp);
                NativeList<AbilityExecutionContinuation> continuations =
                    new NativeList<AbilityExecutionContinuation>(16, Allocator.Temp);

                using var deathCandidates = new NativeList<BattleEvent>(Allocator.Temp);
                using var deathNotifications = new NativeList<BattleEvent>(Allocator.Temp);
                using var deceasedOwners = new NativeList<Entity>(Allocator.Temp);
                using var committedOperations = new NativeList<uint>(Allocator.Temp);
                ctx.CommittedOperations = committedOperations;
                using var actionDamage = new NativeList<ActionDamageTotal>(Allocator.Temp);
                ctx.DeathCandidates = deathCandidates;
                ctx.DeathNotifications = deathNotifications;
                ctx.DeceasedOwners = deceasedOwners;
                ctx.ActionDamage = actionDamage;

                InitializeGameplayMemory(ref state, ref ctx);
                SeedRootFrames(mainEventQueue, ref eventFrames, frameIDCounter, ref ctx);
                ActionControlProcessor.RejectInvalidRequests(ctx.Entities, battle);

                int safetyCounter = 0;
                int previousGeneration = -1;
                uint activeDeathBatch = 0;
                uint independentBoundary = 0;

                while (true)
                {
                    if (
                        ctx.Entities.HasComponent<ActionSchedulerState>(battle)
                        && !ActionQueueService.Healthy(ctx.Entities, battle)
                    )
                        break;
                    if (ctx.DeceasedOwners.Length > 0)
                        CancelDeceasedWork(ref ctx, ref eventFrames, ref continuations, activeDeathBatch);
                    if (!PromoteChainedEvents(chainedEventQueue, ref eventFrames, frameIDCounter, ref ctx))
                        break;
                    if (AdvanceLifecycle(ref activeDeathBatch, ref ctx, in eventFrames, in continuations))
                        continue;
                    if (activeDeathBatch == 0)
                    {
                        if (independentBoundary != 0
                            && !HasBoundaryWork(independentBoundary, in eventFrames, in continuations, ref ctx))
                            independentBoundary = 0;
                        if (independentBoundary == 0 && PublishActionCompletion(ref ctx, in eventFrames, in continuations))
                            continue;
                    }

                    if (
                        TryResumeReadyContinuation(
                            ref continuations,
                            ref eventFrames,
                            chainedEventQueue,
                            executionRequestQueue,
                            ref ctx,
                            activeDeathBatch,
                            independentBoundary,
                            ref safetyCounter
                        )
                    )
                        continue;

                    if (
                        !TryGetLowestActiveGeneration(
                            in eventFrames,
                            in continuations,
                            activeDeathBatch,
                            independentBoundary,
                            ref ctx,
                            out ushort activeGeneration
                        )
                    )
                    {
                        if (continuations.Length > 0)
                        {
                            Logging.Warn(
                                LogCategory.Event,
                                "[Scheduler] No runnable event work exists "
                                    + "but VM continuations are still waiting."
                            );
                        }

                        break;
                    }

                    if (activeGeneration != previousGeneration)
                    {
                        previousGeneration = activeGeneration;

                        Logging.Info(
                            LogCategory.Event,
                            $"Processing generation " + $"{activeGeneration}."
                        );
                    }

                    if (++safetyCounter > MAX_EXECUTIONS)
                    {
                        Logging.Warn(
                            LogCategory.Event,
                            "[Battle] Event execution limit exceeded; scheduler halted."
                        );

                        ActionQueueService.Fail(
                            state.EntityManager,
                            battle,
                            SchedulerFailure.EventEngineUnsettled
                        );

                        break;
                    }

                    int requestIndex = FindBestExecutionRequestIndex(
                        in eventFrames,
                        in continuations,
                        activeDeathBatch,
                        independentBoundary,
                        ref ctx,
                        activeGeneration
                    );

                    if (requestIndex >= 0)
                    {
                        var request = executionRequestQueue[requestIndex];
                        int parent = FindFrameIndexByID(in eventFrames, request.EmissionContext.CurrentFrameID);
                        int gate = FindRequiredBoundary(in eventFrames, parent, ref ctx);
                        if (gate >= 0)
                        {
                            Arbitrate(ref state, ref ctx, ref eventFrames, gate, ref safetyCounter);
                            continue;
                        }
                        executionRequestQueue.RemoveAt(requestIndex);
                        ExecuteBehaviourRequest(
                            request,
                            ref eventFrames,
                            ref continuations,
                            frameIDCounter,
                            ref independentBoundary,
                            ref ctx
                        );
                        continue;
                    }

                    int frameIndex = FindTopFrameIndexForGeneration(
                        in eventFrames,
                        activeDeathBatch,
                        independentBoundary,
                        activeGeneration
                    );

                    if (frameIndex < 0)
                    {
                        Logging.Warn(
                            LogCategory.Event,
                            $"[Scheduler] Generation "
                                + $"{activeGeneration} was reported active "
                                + $"but no runnable work could be found."
                        );

                        break;
                    }

                    ref EventFrame frame = ref eventFrames.ElementAt(frameIndex);
                    int boundary = FindRequiredBoundary(in eventFrames, frameIndex, ref ctx);
                    if (boundary >= 0)
                    {
                        Arbitrate(ref state, ref ctx, ref eventFrames, boundary, ref safetyCounter);
                        continue;
                    }

                    if (CausalValidity.State(ctx.Entities, battle, frame.Event.Validity) != ValidityState.Valid)
                    {
                        ActionQueueService.Fail(ctx.Entities, battle, SchedulerFailure.EventEngineUnsettled);
                        break;
                    }
                    ProcessFrameStep(ref state, ref ctx, ref frame, executionRequestQueue);
                }

                bool unsettled =
                    continuations.Length != 0
                    || chainedEventQueue.Length != 0
                    || executionRequestQueue.Length != 0
                    || ctx.DeathCandidates.Length != 0
                    || activeDeathBatch != 0
                    || ActionQueueService.HasPendingFrameControls(ctx.Entities, battle);
                for (int pending = 0; pending < eventFrames.Length; pending++)
                    if (!eventFrames[pending].Completed)
                        unsettled = true;
                if (!unsettled && ActionQueueService.Healthy(ctx.Entities, battle))
                {
                    unsettled = !CausalValidity.SettleDrain(ctx.CausalScopes);
                    if (!unsettled)
                        FinishBehaviourRetirements(ref state, ref ctx);
                }
                if (unsettled)
                    ActionQueueService.Fail(
                        ctx.Entities,
                        battle,
                        SchedulerFailure.EventEngineUnsettled
                    );
                if (
                    !ctx.Entities.HasComponent<ActionSchedulerState>(battle)
                    || ActionQueueService.Healthy(ctx.Entities, battle)
                )
                    EmitCompletedActionFacts(
                        ref ctx,
                        in eventFrames,
                        chainedEventQueue,
                        executionRequestQueue,
                        in continuations
                    );

                continuations.Dispose();
                eventFrames.Dispose();
            }
        }

        private void FinishBehaviourRetirements(ref SystemState state, ref BattleContext context)
        {
            foreach (var (owner, entity) in SystemAPI.Query<RefRO<OwnedBattle>>()
                .WithAll<BehaviourReference>().WithEntityAccess())
                if (owner.ValueRO.Battle == context.Battle)
                    BehaviourRegistration.FinishRetirements(context.Entities, context.Battle, entity);
            GameplayMemoryStore.FinishRetiredScopes(context.Entities, context.Battle);
        }

        private void SeedRootFrames(
            DynamicBuffer<BattleEvent> mainEventQueue,
            ref NativeList<EventFrame> eventFrames,
            RefRW<BattleEventFrameIDCounter> frameIDCounter, ref BattleContext ctx
        )
        {
            if (!CanAllocateFrames(frameIDCounter, mainEventQueue.Length, ref ctx)) return;
            for (int i = mainEventQueue.Length - 1; i >= 0; i--)
            {
                AdmitFrame(mainEventQueue[i], ref eventFrames, frameIDCounter, ref ctx);
            }

            mainEventQueue.Clear();
        }

        private bool PromoteChainedEvents(
            DynamicBuffer<ChainedBattleEvent> chainedEventQueue,
            ref NativeList<EventFrame> eventFrames,
            RefRW<BattleEventFrameIDCounter> frameIDCounter, ref BattleContext ctx
        )
        {
            if (!CanAllocateFrames(frameIDCounter, chainedEventQueue.Length, ref ctx)) return false;
            for (int i = chainedEventQueue.Length - 1; i >= 0; i--)
            {
                AdmitFrame(chainedEventQueue[i].Event, ref eventFrames, frameIDCounter, ref ctx);
            }

            chainedEventQueue.Clear();
            return true;
        }

        private void AdmitFrame(BattleEvent evt, ref NativeList<EventFrame> frames,
            RefRW<BattleEventFrameIDCounter> frameIDCounter, ref BattleContext ctx)
        {
            // Keep the action scope even for native producers that only supply live action metadata.
            var action = CausalScope.Action(evt.ActionData.ActionExecutionID);
            if (evt.ActionData.HasActionContext
                && ActionResolution.Find(ctx.ActionExecutionStates, evt.ActionData.ActionExecutionID) < 0)
                return;
            var operation = CausalScope.Operation(evt.ExecutionData.OperationID);
            if (evt.Validity.Key == 0)
                evt.Validity = CausalValidity.HasScope(ctx.CausalScopes, operation) ? operation : action;
            if (CausalValidity.State(ctx.Entities, ctx.Battle, evt.Validity) == ValidityState.Invalid
                || CausalValidity.State(ctx.Entities, ctx.Battle, action) == ValidityState.Invalid
                || CausalValidity.State(ctx.Entities, ctx.Battle, operation) == ValidityState.Invalid)
                return;

            var interception = InterceptionPolicy.Scope(evt.Type);
            if (interception == InterruptionScope.Operation && operation.Key == 0)
            {
                // An independently emitted root operation uses the same allocator as a VM op.
                evt.ExecutionData.OperationID = OperationIDAllocator.Allocate(ctx.OperationCounter, ctx.CausalScopes, ref evt.Validity);
                if (!evt.ExecutionData.HasOperation)
                {
                    ActionQueueService.Fail(ctx.Entities, ctx.Battle, SchedulerFailure.IdentityExhausted);
                    return;
                }
                operation = CausalScope.Operation(evt.ExecutionData.OperationID);
            }

            if (IsOrdinary(in evt) && (CharacterLifecycle.IsDead(ctx.Entities, evt.Source)
                || CharacterLifecycle.IsDead(ctx.Entities, evt.ExecutionOwner)))
            {
                CausalValidity.Decide(ctx.CausalScopes, evt.Validity, EventResolutionOutcome.Cancelled);
                return;
            }
            uint frameID = RetrieveNextFrameID(frameIDCounter);
            if (evt.ExecutionData.BoundaryID == 0)
                evt.ExecutionData.BoundaryID = frameID;
            var frame = EventFrame.Start(frameID, evt);
            var boundary = interception == InterruptionScope.Action ? action : operation;
            if (frame.Phase == BattleEventPhase.Interception &&
                (evt.Validity.Key != boundary.Key || !CausalValidity.OwnBoundaryPending(ctx.CausalScopes, boundary)))
            {
                // Operation and action source events represent a single engine-issued attempt.
                // An old or duplicate source cannot reopen a settled authorization boundary.
                return;
            }
            if (interception == InterruptionScope.Action)
                for (int i = 0; i < frames.Length; i++)
                    if (frames[i].Event.Type == evt.Type && frames[i].Event.Validity.Key == evt.Validity.Key)
                        return;
            ValidateFrame(in frame);
            frames.Add(frame);
        }

        private void SettleInvalidFrames(ref BattleContext ctx, ref NativeList<EventFrame> frames)
        {
            for (int i = 0; i < frames.Length; i++)
            {
                ref var frame = ref frames.ElementAt(i);
                if (frame.Completed || (CausalValidity.State(ctx.Entities, ctx.Battle, frame.Event.Validity) != ValidityState.Invalid
                    && CausalValidity.State(ctx.Entities, ctx.Battle, CausalScope.Action(frame.Event.ActionData.ActionExecutionID)) != ValidityState.Invalid))
                    continue;
                frame.Outcome = EventResolutionOutcome.Cancelled;
                frame.Completed = true;
            }
        }

        private bool TryGetLowestActiveGeneration(
            in NativeList<EventFrame> eventFrames,
            in NativeList<AbilityExecutionContinuation> continuations,
            uint activeBatch, uint independentBoundary, ref BattleContext ctx,
            out ushort generation
        )
        {
            generation = ushort.MaxValue;

            bool found = false;

            for (int i = 0; i < eventFrames.Length; i++)
            {
                EventFrame frame = eventFrames[i];

                if (!frame.Runnable || !InActiveBoundary(activeBatch, independentBoundary, in frame.Event.ExecutionData))
                    continue;

                ushort candidateGeneration = frame.Event.StructuralData.Generation;

                if (!found || candidateGeneration < generation)
                {
                    generation = candidateGeneration;
                    found = true;
                }
            }

            foreach (var request in ctx.ExecutionRequests)
            {
                if (!InActiveBoundary(activeBatch, independentBoundary, in request.EmissionContext.ExecutionData)
                    || IsExecutionRequestBlocked(in eventFrames, in request)
                    || WaitsForBoundary(in request, activeBatch, in eventFrames, in continuations, ref ctx))
                {
                    continue;
                }

                ushort candidateGeneration = request.EmissionContext.StructuralData.Generation;

                if (!found || candidateGeneration < generation)
                {
                    generation = candidateGeneration;
                    found = true;
                }
            }

            return found;
        }

        private int FindTopFrameIndexForGeneration(
            in NativeList<EventFrame> eventFrames, uint activeBatch, uint independentBoundary,
            ushort generation
        )
        {
            for (int i = eventFrames.Length - 1; i >= 0; i--)
            {
                EventFrame frame = eventFrames[i];

                if (!frame.Runnable || !InActiveBoundary(activeBatch, independentBoundary, in frame.Event.ExecutionData))
                    continue;
                if (frame.Event.StructuralData.Generation != generation)
                    continue;

                return i;
            }

            return -1;
        }

        private int FindBestExecutionRequestIndex(
            in NativeList<EventFrame> eventFrames,
            in NativeList<AbilityExecutionContinuation> continuations,
            uint activeBatch, uint independentBoundary, ref BattleContext ctx, ushort generation
        )
        {
            int bestIndex = -1;

            var executionRequestQueue = ctx.ExecutionRequests;
            BehaviourExecutionComparer comparer = new BehaviourExecutionComparer();

            for (int i = 0; i < executionRequestQueue.Length; i++)
            {
                BehaviourExecutionRequest candidate = executionRequestQueue[i];

                if (!InActiveBoundary(activeBatch, independentBoundary, in candidate.EmissionContext.ExecutionData)
                    || IsExecutionRequestBlocked(in eventFrames, in candidate)
                    || WaitsForBoundary(in candidate, activeBatch, in eventFrames, in continuations, ref ctx))
                {
                    continue;
                }

                if (candidate.EmissionContext.StructuralData.Generation != generation)
                {
                    continue;
                }

                if (bestIndex < 0)
                {
                    bestIndex = i;
                    continue;
                }

                BehaviourExecutionRequest currentBest = executionRequestQueue[bestIndex];

                if (comparer.Compare(candidate, currentBest) < 0)
                {
                    bestIndex = i;
                }
            }

            return bestIndex;
        }

        private void ExecuteBehaviourRequest(
            BehaviourExecutionRequest request,
            ref NativeList<EventFrame> eventFrames,
            ref NativeList<AbilityExecutionContinuation> continuations,
            RefRW<BattleEventFrameIDCounter> frameIDCounter,
            ref uint independentBoundary,
            ref BattleContext ctx
        )
        {
            int parentFrameIndex = FindFrameIndexByID(
                in eventFrames,
                request.EmissionContext.CurrentFrameID
            );

            if (parentFrameIndex < 0)
            {
                if (CausalValidity.State(ctx.Entities, ctx.Battle, request.EmissionContext.Validity) == ValidityState.Invalid)
                    return;
                Logging.Warn(
                    LogCategory.Event,
                    $"Behaviour request could not find parent Frame "
                        + $"{request.EmissionContext.CurrentFrameID}."
                );

                return;
            }

            ref EventFrame parentFrame = ref eventFrames.ElementAt(parentFrameIndex);
            bool deferred = request.WaitForBoundary != 0;
            if (request.Phase == BattleEventPhase.PostResolution && !deferred)
                parentFrame.PendingPostRequests--;
            if ((parentFrame.Completed && !deferred) || parentFrame.Outcome == EventResolutionOutcome.Cancelled
                || CausalValidity.State(ctx.Entities, ctx.Battle, request.EmissionContext.Validity) != ValidityState.Valid
                || (!request.IsActionProgram &&
                SuppressedReaction.Matches(ctx.Entities, request.Owner, parentFrame.Event.Type, request.Phase)))
                return;

            if (!request.IsActionProgram && !behaviourStateLookup.HasBuffer(request.Owner))
            {
                Logging.Warn(LogCategory.Event, "Missing BehaviourRuntimeState buffer.");

                return;
            }

            DynamicBuffer<BehaviourRuntimeState> stateBuffer = behaviourStateLookup.HasBuffer(
                request.Owner
            )
                ? behaviourStateLookup[request.Owner]
                : default;

            if (deferred)
            {
                if (!CanAllocateFrames(frameIDCounter, 1, ref ctx)) return;
                independentBoundary = RetrieveNextFrameID(frameIDCounter);
                request.EmissionContext.ExecutionData = new EventExecutionData { BoundaryID = independentBoundary };
                request.EmissionContext.ActionData.CausingExecutionID = request.EmissionContext.ActionData.ActionExecutionID;
                request.EmissionContext.ActionData.ActionExecutionID = 0;
            }
            AbilityExecutionResult result = BehaviourExecutor.Execute(
                request,
                ref parentFrame.Event,
                ref ctx,
                stateBuffer,
                out AbilityExecutionFrame executionFrame
            );
            if (result.Status == AbilityExecutionStatus.Aborted)
                ActionQueueService.Fail(
                    ctx.Entities,
                    ctx.Battle,
                    SchedulerFailure.EventEngineUnsettled
                );

            if (deferred && result.Status == AbilityExecutionStatus.Completed)
                ActionControlProcessor.ApplyFrame(ctx.Entities, ctx.Battle, parentFrame.ID);

            if (result.Status == AbilityExecutionStatus.Yielded)
            {
                parentFrame.PendingVMContinuations++;

                Logging.Info(
                    LogCategory.Event,
                    $"[VM SUSPEND] "
                        + $"ParentFrame={parentFrame.ID} | "
                        + $"ParentOperation={parentFrame.Event.ExecutionData.OperationID} | "
                        + $"NewOperation={result.WaitingOperationID}"
                );

                continuations.Add(
                    new AbilityExecutionContinuation
                    {
                        Frame = executionFrame,
                        Request = request,
                        BaseEmissionContext = request.EmissionContext,
                        ParentFrameID = parentFrame.ID,
                        Detached = deferred,
                        WaitingOperationID = result.WaitingOperationID,
                    }
                );
            }
        }

        private int FindFrameIndexByID(in NativeList<EventFrame> eventFrames, uint frameID)
        {
            if (frameID == EventStructuralData.InvalidParentFrameID) return -1;
            for (int i = eventFrames.Length - 1; i >= 0; i--)
            {
                if (eventFrames[i].ID == frameID)
                    return i;
            }

            return -1;
        }

        private void ProcessFrameStep(
            ref SystemState state,
            ref BattleContext ctx,
            ref EventFrame frame,
            DynamicBuffer<BehaviourExecutionRequest> executionRequestQueue
        )
        {
            switch (frame.Phase)
            {
                case BattleEventPhase.PreResolution:
                {
                    if (!frame.PhaseStarted)
                    {
                        BuildExecutionRequests(
                            ref state,
                            ref ctx,
                            frame.Event,
                            frame.ID,
                            frame.Phase,
                            executionRequestQueue
                        );

                        frame.PhaseStarted = true;

                        return;
                    }

                    ActionControlProcessor.ApplyFrame(ctx.Entities, ctx.Battle, frame.ID);
                    if (ActionResolution.Suppress(ref ctx, frame.Event))
                    {
                        frame.Outcome = EventResolutionOutcome.Suppressed;
                        frame.Completed = true;
                        return;
                    }
                    frame.Phase = BattleEventPhase.Resolution;

                    frame.PhaseStarted = false;

                    return;
                }

                case BattleEventPhase.Resolution:
                {
                    if (!frame.PhaseStarted)
                    {
                        EventEmissionContext emissionContext = new EventEmissionContext
                        {
                            StructuralData = frame.Event.StructuralData,
                            ActionData = frame.Event.ActionData,
                            ExecutionData = frame.Event.ExecutionData,
                            Validity = frame.Event.Validity,
                            CurrentFrameID = frame.ID,
                            ExecutionOwner = frame.Event.ExecutionOwner,
                            AllowDeadExecution = frame.Event.AllowDeadExecution,
                            BehaviourInstanceID = frame.Event.BehaviourInstanceID,
                            OriginInstanceID = frame.Event.OriginInstanceID,
                        };

                        BattleEventResolver.Resolve(frame.Event, ref ctx, in emissionContext);
                        frame.Outcome = EventResolutionOutcome.Resolved;
                        if (frame.Event.Type == BattleEventType.ActionAttemptStarted)
                        {
                            int index = ActionResolution.Find(ctx.ActionExecutionStates, frame.Event.ActionData.ActionExecutionID);
                            if (index >= 0 && ctx.ActionExecutionStates[index].Outcome == ActionOutcome.Restricted)
                                frame.Outcome = EventResolutionOutcome.Restricted;
                        }

                        frame.PhaseStarted = true;

                        return;
                    }

                    ActionControlProcessor.ApplyFrame(ctx.Entities, ctx.Battle, frame.ID);
                    if (ActionResolution.Suppress(ref ctx, frame.Event))
                    {
                        frame.Outcome = EventResolutionOutcome.Suppressed;
                        frame.Completed = true;
                        return;
                    }
                    frame.Phase = BattleEventPhase.PostResolution;

                    frame.PhaseStarted = false;

                    return;
                }

                case BattleEventPhase.PostResolution:
                {
                    if (!frame.PhaseStarted)
                    {
                        frame.PendingPostRequests = BuildExecutionRequests(
                            ref state,
                            ref ctx,
                            frame.Event,
                            frame.ID,
                            frame.Phase,
                            executionRequestQueue
                        );

                        frame.PhaseStarted = true;

                        return;
                    }

                    ActionControlProcessor.ApplyFrame(ctx.Entities, ctx.Battle, frame.ID);
                    frame.Completed = true;

                    return;
                }
            }
        }

        private int BuildExecutionRequests(
            ref SystemState state,
            ref BattleContext ctx,
            BattleEvent evt,
            uint currentFrameID,
            BattleEventPhase phase,
            DynamicBuffer<BehaviourExecutionRequest> executionRequestQueue
        )
        {
            NativeList<BehaviourExecutionRequest> executionList =
                new NativeList<BehaviourExecutionRequest>(Allocator.Temp);

            CollectRequests(ref state, ref ctx, evt, currentFrameID, phase, ref executionList);
            executionList.Sort(new BehaviourExecutionComparer());

            int count = 0;
            for (int i = 0; i < executionList.Length; i++)
            {
                var request = executionList[i];
                if (request.WaitForBoundary == 0) count++;
                executionRequestQueue.Add(request);
            }

            executionList.Dispose();
            return count;
        }

        private void CollectRequests(ref SystemState state, ref BattleContext ctx, BattleEvent evt,
            uint currentFrameID, BattleEventPhase phase, ref NativeList<BehaviourExecutionRequest> executionList)
        {
            foreach (
                var (behaviours, owner, entity) in SystemAPI
                    .Query<DynamicBuffer<BehaviourReference>, RefRO<OwnedBattle>>()
                    .WithEntityAccess()
            )
            {
                if (owner.ValueRO.Battle != ctx.Battle)
                    continue;
                TriggerCollector.CollectFromEntity(
                    entity,
                    behaviours,
                    ref ctx,
                    evt,
                    currentFrameID,
                    phase,
                    ref executionList
                );
            }

        }

        private bool HasPendingCausalOperationWork(
            uint operationID,
            in NativeList<EventFrame> eventFrames,
            DynamicBuffer<ChainedBattleEvent> chainedEventQueue,
            DynamicBuffer<BehaviourExecutionRequest> executionRequestQueue,
            in NativeList<AbilityExecutionContinuation> continuations
        )
        {
            if (operationID == EventExecutionData.InvalidOperationID)
            {
                return false;
            }

            for (int i = 0; i < eventFrames.Length; i++)
            {
                EventFrame frame = eventFrames[i];

                if (frame.Completed)
                    continue;

                if (frame.Event.ExecutionData.HasSettlement(operationID))
                {
                    return true;
                }
            }

            for (int i = 0; i < continuations.Length; i++)
            {
                AbilityExecutionContinuation continuation = continuations[i];

                if (continuation.BaseEmissionContext.ExecutionData.HasSettlement(operationID))
                {
                    return true;
                }
            }

            for (int i = 0; i < chainedEventQueue.Length; i++)
            {
                if (chainedEventQueue[i].Event.ExecutionData.HasSettlement(operationID))
                {
                    return true;
                }
            }

            for (int i = 0; i < executionRequestQueue.Length; i++)
            {
                if (
                    executionRequestQueue[i].WaitForBoundary == 0
                    && executionRequestQueue[i].EmissionContext.ExecutionData.HasSettlement(operationID)
                )
                {
                    return true;
                }
            }

            return false;
        }

        private bool HasPendingActionWork(
            uint actionExecutionID,
            in NativeList<EventFrame> eventFrames,
            DynamicBuffer<ChainedBattleEvent> chainedEventQueue,
            DynamicBuffer<BehaviourExecutionRequest> executionRequestQueue,
            in NativeList<AbilityExecutionContinuation> continuations
        )
        {
            if (actionExecutionID == EventActionData.InvalidExecutionID)
            {
                return false;
            }

            for (int i = 0; i < eventFrames.Length; i++)
            {
                EventFrame frame = eventFrames[i];

                if (frame.Completed)
                    continue;

                if (frame.Event.ActionData.ActionExecutionID == actionExecutionID)
                {
                    return true;
                }
            }

            for (int i = 0; i < continuations.Length; i++)
            {
                AbilityExecutionContinuation continuation = continuations[i];

                if (
                    continuation.BaseEmissionContext.ActionData.ActionExecutionID
                    == actionExecutionID
                )
                {
                    return true;
                }
            }

            for (int i = 0; i < chainedEventQueue.Length; i++)
            {
                if (chainedEventQueue[i].Event.ActionData.ActionExecutionID == actionExecutionID)
                {
                    return true;
                }
            }

            for (int i = 0; i < executionRequestQueue.Length; i++)
            {
                if (
                    executionRequestQueue[i].EmissionContext.ActionData.ActionExecutionID
                    == actionExecutionID
                )
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryResumeReadyContinuation(
            ref NativeList<AbilityExecutionContinuation> continuations,
            ref NativeList<EventFrame> eventFrames,
            DynamicBuffer<ChainedBattleEvent> chainedEventQueue,
            DynamicBuffer<BehaviourExecutionRequest> executionRequestQueue,
            ref BattleContext ctx, uint activeBatch, uint independentBoundary,
            ref int executions
        )
        {
            for (int i = continuations.Length - 1; i >= 0; i--)
            {
                AbilityExecutionContinuation continuation = continuations[i];

                int parentFrameIndex = FindFrameIndexByID(
                    in eventFrames,
                    continuation.ParentFrameID
                );

                if (parentFrameIndex < 0)
                {
                    Logging.Warn(
                        LogCategory.Event,
                        $"[Scheduler] VM continuation could not "
                            + $"find parent Frame "
                            + $"{continuation.ParentFrameID}."
                    );

                    ActionQueueService.Fail(
                        ctx.Entities,
                        ctx.Battle,
                        SchedulerFailure.EventEngineUnsettled
                    );
                    continuations.RemoveAt(i);
                    return true;
                }

                ref EventFrame parentFrame = ref eventFrames.ElementAt(parentFrameIndex);

                if (!InActiveBoundary(activeBatch, independentBoundary, in continuation.BaseEmissionContext.ExecutionData))
                    continue;
                Entity behaviourOwner = continuation.Frame.BehaviourOwner;

                // Waiting for an operation imposes ordering. The VM tail still belongs
                // to the scope in which it started, regardless of that operation's verdict.
                if ((parentFrame.Completed && !continuation.Detached)
                    || CausalValidity.State(ctx.Entities, ctx.Battle, continuation.BaseEmissionContext.Validity) == ValidityState.Invalid
                    || !BehaviourExecutor.TryResolve(continuation.Request, in parentFrame.Event, ref ctx, out _, resuming: true)
                    || (!continuation.Request.IsActionProgram && SuppressedReaction.Matches(
                        ctx.Entities, behaviourOwner, parentFrame.Event.Type, continuation.Frame.Phase)))
                {
                    UnblockVMContinuation(ref parentFrame);
                    continuations.RemoveAt(i);
                    return true;
                }

                if (
                    HasPendingCausalOperationWork(
                        continuation.WaitingOperationID,
                        in eventFrames,
                        chainedEventQueue,
                        executionRequestQueue,
                        in continuations
                    )
                )
                {
                    continue;
                }

                if (
                    !continuation.Request.IsActionProgram
                    && !behaviourStateLookup.HasBuffer(behaviourOwner)
                )
                {
                    Logging.Warn(
                        LogCategory.Event,
                        "[Scheduler] Resuming VM is missing " + "BehaviourRuntimeState buffer."
                    );

                    ActionQueueService.Fail(
                        ctx.Entities,
                        ctx.Battle,
                        SchedulerFailure.EventEngineUnsettled
                    );
                    UnblockVMContinuation(ref parentFrame);

                    continuations.RemoveAt(i);

                    return true;
                }

                DynamicBuffer<BehaviourRuntimeState> stateBuffer = behaviourStateLookup.HasBuffer(
                    behaviourOwner
                )
                    ? behaviourStateLookup[behaviourOwner]
                    : default;

                Logging.Info(
                    LogCategory.Event,
                    $"[VM RESUME] "
                        + $"ParentFrame={continuation.ParentFrameID} | "
                        + $"CompletedOperation={continuation.WaitingOperationID} | "
                        + $"ResumeIP={continuation.Frame.InstructionPointer}"
                );

                if (++executions > MAX_EXECUTIONS)
                {
                    ActionQueueService.Fail(ctx.Entities, ctx.Battle, SchedulerFailure.EventEngineUnsettled);
                    return true;
                }

                AbilityExecutionResult result = BehaviourExecutor.Resume(
                    ref continuation,
                    ref parentFrame.Event,
                    ref ctx,
                    stateBuffer
                );

                if (result.Status == AbilityExecutionStatus.Yielded)
                {
                    Logging.Info(
                        LogCategory.Event,
                        $"[VM RE-YIELD] "
                            + $"NewOperation={result.WaitingOperationID} | "
                            + $"ResumeIP={continuation.Frame.InstructionPointer}"
                    );

                    continuation.WaitingOperationID = result.WaitingOperationID;

                    continuations[i] = continuation;

                    return true;
                }
                if (result.Status == AbilityExecutionStatus.Aborted)
                    ActionQueueService.Fail(
                        ctx.Entities,
                        ctx.Battle,
                        SchedulerFailure.EventEngineUnsettled
                    );
                if (continuation.Detached && result.Status == AbilityExecutionStatus.Completed)
                    ActionControlProcessor.ApplyFrame(ctx.Entities, ctx.Battle, parentFrame.ID);
                // Completed OR Aborted. Aborted execution halts the battle; it cannot report success.
                UnblockVMContinuation(ref parentFrame);

                Logging.Info(
                    LogCategory.Event,
                    $"[VM COMPLETE] "
                        + $"ParentFrame={continuation.ParentFrameID} | "
                        + $"Program={continuation.Frame.ProgramIndex}"
                );

                continuations.RemoveAt(i);

                return true;
            }

            return false;
        }

        private void EmitCompletedActionFacts(
            ref BattleContext ctx,
            in NativeList<EventFrame> eventFrames,
            DynamicBuffer<ChainedBattleEvent> chainedEventQueue,
            DynamicBuffer<BehaviourExecutionRequest> executionRequestQueue,
            in NativeList<AbilityExecutionContinuation> continuations
        )
        {
            for (int i = ctx.ActionExecutionStates.Length - 1; i >= 0; i--)
            {
                ActionExecutionState actionState = ctx.ActionExecutionStates[i];

                if (
                    HasPendingActionWork(
                        actionState.ActionExecutionID,
                        in eventFrames,
                        chainedEventQueue,
                        executionRequestQueue,
                        in continuations
                    )
                )
                {
                    continue;
                }

                ActionResolution.Finish(ref ctx, actionState);

                ctx.ActionExecutionStates.RemoveAt(i);
            }
        }

        private bool IsExecutionRequestBlocked(
            in NativeList<EventFrame> eventFrames,
            in BehaviourExecutionRequest request
        )
        {
            int parentIndex = FindFrameIndexByID(
                in eventFrames,
                request.EmissionContext.CurrentFrameID
            );

            if (parentIndex < 0)
                return false;

            EventFrame parent = eventFrames[parentIndex];
            return !parent.Completed && (parent.Phase == BattleEventPhase.Interception || parent.PendingVMContinuations > 0);
        }

        private void UnblockVMContinuation(ref EventFrame parentFrame)
        {
            if (parentFrame.PendingVMContinuations == 0)
            {
                Logging.Warn(
                    LogCategory.Event,
                    $"[Scheduler] Frame {parentFrame.ID} "
                        + "attempted to release a VM continuation "
                        + "but none were registered."
                );

                return;
            }

            parentFrame.PendingVMContinuations--;
        }

        private static bool CanAllocateFrames(RefRW<BattleEventFrameIDCounter> counter, int count, ref BattleContext ctx)
        {
            uint next = counter.ValueRO.NextID;
            if (count == 0 || (next != 0 && (uint)count <= uint.MaxValue - next)) return true;
            ActionQueueService.Fail(ctx.Entities, ctx.Battle, SchedulerFailure.IdentityExhausted);
            return false;
        }

        private uint RetrieveNextFrameID(RefRW<BattleEventFrameIDCounter> counter)
        {
            uint nextID = counter.ValueRO.NextID;

            counter.ValueRW.NextID++;

            return nextID;
        }

        private void LogFrameCreated(string origin, in EventFrame frame)
        {
            EventStructuralData data = frame.Event.StructuralData;

            Logging.Info(
                LogCategory.Event,
                $"[{origin}] "
                    + $"Frame={frame.ID} | "
                    + $"Parent={data.ParentFrameID} | "
                    + $"Group={data.GroupID} | "
                    + $"Gen={data.Generation} | "
                    + $"Type={frame.Event.Type} | "
                    + $"Source={frame.Event.Source.Index} | "
                    + $"Target={frame.Event.Target.Index}"
            );
        }

        private void LogFrameResolution(in EventFrame frame)
        {
            EventStructuralData data = frame.Event.StructuralData;

            Logging.Info(
                LogCategory.Event,
                $"[RESOLVE] "
                    + $"Frame={frame.ID} | "
                    + $"Parent={data.ParentFrameID} | "
                    + $"Group={data.GroupID} | "
                    + $"Gen={data.Generation} | "
                    + $"Type={frame.Event.Type}"
            );
        }

        private void ValidateFrame(in EventFrame frame)
        {
            if (!frame.Event.StructuralData.HasStructuralData)
            {
                Logging.Warn(
                    LogCategory.Event,
                    $"[EVENT STRUCTURE] Frame "
                        + $"{frame.ID} "
                        + $"({frame.Event.Type}) has no valid "
                        + $"structural data."
                );
            }
        }
    }
}
