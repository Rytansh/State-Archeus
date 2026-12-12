using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Runtime;
using Archeus.Gameplay.Stats;
using Unity.Entities;
using Archeus.Battle.VM.Execution;
using Archeus.Battle.Events.Context;

namespace Archeus.Battle.Scheduling
{
    internal struct EcsActionQueue : IActionQueueStorage<PlannedAction>
    {
        private DynamicBuffer<PlannedAction> buffer;

        public EcsActionQueue(DynamicBuffer<PlannedAction> buffer) => this.buffer = buffer;

        public int Count => buffer.Length;
        public PlannedAction this[int index]
        {
            get => buffer[index];
            set => buffer[index] = value;
        }

        public void Add(PlannedAction value) => buffer.Add(value);

        public void RemoveAt(int index) => buffer.RemoveAt(index);
    }

    public static class ActionQueueService
    {
        public static void AddBattleData(EntityCommandBuffer ecb, Entity battle)
        {
            ecb.AddComponent(
                battle,
                new ActionSchedulerCounters
                {
                    NextQueueActionID = 1,
                    NextControlID = 1,
                    NextSelectionID = 1,
                }
            );
            ecb.AddComponent<ActionSchedulerState>(battle);
            ecb.AddComponent<BattleDeathCounter>(battle);
            GameplayMemoryStore.AddBattleData(ecb, battle);
            ecb.AddBuffer<ActionControlRequest>(battle);
            ecb.AddBuffer<ActionControlResult>(battle);
            ecb.AddBuffer<ArmedActionControl>(battle);
            ecb.AddBuffer<ActionOutcomeRecord>(battle);
            ecb.AddBuffer<Archeus.Battle.Events.Context.CausalScopeRecord>(battle);
            ecb.AddBuffer<PendingContextTransition>(battle);
            ecb.AddBuffer<PendingStageSkip>(battle);
            ecb.AddBuffer<PendingInterruptSelection>(battle);
        }

        public static bool TryActive(
            EntityManager em,
            Entity battle,
            out Entity context,
            out AttackingStageExecutionContext data
        )
        {
            context = Entity.Null;
            data = default;
            if (!em.Exists(battle) || !em.HasComponent<AttackingStageExecutionInstance>(battle))
                return false;
            context = em.GetComponentData<AttackingStageExecutionInstance>(battle).Context;
            if (
                !em.Exists(context)
                || !em.HasComponent<AttackingStageExecutionContext>(context)
                || !em.HasComponent<OwnedBattle>(context)
                || em.GetComponentData<OwnedBattle>(context).Battle != battle
            )
                return false;
            data = em.GetComponentData<AttackingStageExecutionContext>(context);
            return data.Battle == battle
                && data.ExecutionStatus == AttackingStageExecutionStatus.Active;
        }

        public static bool HasPendingFrameControls(EntityManager em, Entity battle)
        {
            if (!em.HasBuffer<ActionControlRequest>(battle)) return false;
            foreach (var request in em.GetBuffer<ActionControlRequest>(battle, true))
                if (request.FrameID != 0) return true;
            return false;
        }

        public static bool IsSettled(EntityManager em, Entity battle)
        {
            return (
                    !em.HasBuffer<ActionExecutionState>(battle)
                    || em.GetBuffer<ActionExecutionState>(battle).Length == 0
                )
                && (
                    !em.HasBuffer<BattleEvent>(battle)
                    || em.GetBuffer<BattleEvent>(battle).Length == 0
                )
                && (
                    !em.HasBuffer<ChainedBattleEvent>(battle)
                    || em.GetBuffer<ChainedBattleEvent>(battle).Length == 0
                )
                && (
                    !em.HasBuffer<BehaviourExecutionRequest>(battle)
                    || em.GetBuffer<BehaviourExecutionRequest>(battle).Length == 0
                ) && !HasPendingFrameControls(em, battle);
        }

        public static bool Healthy(EntityManager em, Entity battle) =>
            em.HasComponent<ActionSchedulerState>(battle)
            && em.GetComponentData<ActionSchedulerState>(battle).Failure == SchedulerFailure.None;

        public static void Fail(EntityManager em, Entity battle, SchedulerFailure reason)
        {
            if (!em.HasComponent<ActionSchedulerState>(battle))
                return;
            var state = em.GetComponentData<ActionSchedulerState>(battle);
            if (state.Failure != SchedulerFailure.None)
                return;
            state.Failure = reason;
            em.SetComponentData(battle, state);
            ActionOrderPublication.Emit(
                em,
                battle,
                SchedulerFactKind.Failed,
                default,
                ActionOutcome.Failed
            );
        }

        // Compatibility entry points for existing scheduler consumers.
        // BattlefieldQueries owns the shared membership predicates.
        public static bool Belongs(EntityManager em, Entity entity, Entity battle) =>
            BattlefieldQueries.Belongs(em, entity, battle);

        public static bool IsOnField(EntityManager em, Entity source, Entity player) =>
            BattlefieldQueries.IsOnField(em, source, player);

        public static bool MeetsLeadActionRestriction(EntityManager em, Entity actor, Entity battle)
        {
            Entity owner = em.GetComponentData<CardOwner>(actor).Player;

            if (!em.HasComponent<LeadCharacter>(owner))
                return true;

            Entity lead = em.GetComponentData<LeadCharacter>(owner).Value;

            if (actor != lead)
                return true;

            if (HasPrimeLeadPrivilege(em, actor, battle))
                return true;

            foreach (BattleParticipant field in em.GetBuffer<BattleParticipant>(owner))
            {
                if (field.Card == actor)
                    continue;

                if (!IsLivingFieldActor(em, field.Card, battle))
                    continue;

                return false;
            }

            return true;
        }

        private static bool HasPrimeLeadPrivilege(EntityManager em, Entity actor, Entity battle)
        {
            if (
                !em.HasComponent<CardDefinitionID>(actor)
                || !em.HasComponent<BattleContentRegistry>(battle)
            )
                return false;

            uint definitionID = em.GetComponentData<CardDefinitionID>(actor).Value;

            var registry = em.GetComponentData<BattleContentRegistry>(
                battle
            ).BattleRegistryReference;

            if (!registry.IsCreated)
                return false;

            ref var characters = ref registry.Value.Characters;

            for (int i = 0; i < characters.Length; i++)
            {
                ref var definition = ref characters[i];

                if (definition.ID == definitionID)
                    return definition.Rarity == (byte)CharacterRarity.PUS;
            }

            return false;
        }

        public static bool IsLivingFieldActor(EntityManager em, Entity actor, Entity battle)
        {
            return BattlefieldQueries.IsLivingCombatant(em, actor, battle);
        }

        public static bool CanReceiveExtraAction(EntityManager em, Entity actor, Entity battle)
        {
            return IsLivingFieldActor(em, actor, battle)
                && MeetsLeadActionRestriction(em, actor, battle)
                && (
                    !em.HasComponent<ActionEligibility>(actor)
                    || em.GetComponentData<ActionEligibility>(actor).ManualMask != 0
                );
        }

        public static bool Definition(
            EntityManager em,
            PlannedAction action,
            out ActionProgramBinding definition
        )
        {
            definition = default;
            bool hasAuthoredType = false;
            if (em.HasBuffer<ActionProgramBinding>(action.Source))
                foreach (var binding in em.GetBuffer<ActionProgramBinding>(action.Source))
                {
                    if (binding.Type != action.CharacterAction)
                        continue;
                    hasAuthoredType = true;
                    if (binding.DefinitionID == action.DefinitionID)
                    {
                        definition = binding;
                        return binding.ProgramIndex >= 0 && binding.EnergyCost >= 0;
                    }
                }
            // A stale/legacy ID 0 must not bypass a character's real authored attack.
            if (hasAuthoredType)
                return false;
            if (
                action.DefinitionID != 0
                || (
                    action.CharacterAction != CharacterActionType.NormalAttack
                    && action.CharacterAction != CharacterActionType.SuperchargedAttack
                )
            )
                return false;
            definition = new ActionProgramBinding
            {
                Type = action.CharacterAction,
                ProgramIndex = -1,
                TargetMode = ActionTargetMode.SingleEnemy,
                EnergyCost =
                    action.CharacterAction == CharacterActionType.SuperchargedAttack ? 5 : 0,
            };
            return em.HasComponent<CharacterRuntimeStatBaseline>(action.Source);
        }

        // VM controls name a type. A character's first authored binding of that type is the default.
        public static bool SelectAutomaticDefinition(EntityManager em, ref PlannedAction action)
        {
            if (em.HasBuffer<ActionProgramBinding>(action.Source))
                foreach (var binding in em.GetBuffer<ActionProgramBinding>(action.Source, true))
                    if (binding.Type == action.CharacterAction)
                    {
                        action.DefinitionID = binding.DefinitionID;
                        return true;
                    }
            return action.CharacterAction is CharacterActionType.NormalAttack or CharacterActionType.SuperchargedAttack;
        }

        public static bool IsRestricted(EntityManager em, Entity battle, in PlannedAction action, bool manual)
        {
            if (!MeetsLeadActionRestriction(em, action.Source, battle))
                return true;
            if (!em.HasComponent<ActionEligibility>(action.Source))
                return false;
            var eligibility = em.GetComponentData<ActionEligibility>(action.Source);
            uint allowed = manual ? eligibility.ManualMask : eligibility.AutomaticMask;
            return (allowed & ActionEligibility.Mask(action.CharacterAction)) == 0;
        }

        public static bool Validate(
            EntityManager em,
            Entity battle,
            AttackingStageExecutionContext context,
            ref PlannedAction action,
            bool manual,
            out ActionProgramBinding definition
        )
        {
            return PrepareAttempt(em, battle, context, ref action, manual, out definition)
                && !IsRestricted(em, battle, action, manual);
        }

        public static bool CanQueueAutomaticAttempt(EntityManager em, Entity battle,
            AttackingStageExecutionContext context, ref PlannedAction action)
        {
            return PrepareAttempt(em, battle, context, ref action, false, out _) &&
                (action.RestrictedAttempt switch
                {
                    RestrictedAttemptPolicy.ObserveRestricted => true,
                    RestrictedAttemptPolicy.RejectRestricted => !IsRestricted(em, battle, action, false),
                    _ => false,
                });
        }

        public static bool PrepareAttempt(
            EntityManager em,
            Entity battle,
            AttackingStageExecutionContext context,
            ref PlannedAction action,
            bool manual,
            out ActionProgramBinding definition
        )
        {
            definition = default;
            if (
                action.InheritedSource != Entity.Null
                && !Belongs(em, action.InheritedSource, battle)
            )
                return false;
            if (
                action.ActionType != PlannedActionType.CharacterAction
                || (
                    action.CharacterAction == CharacterActionType.None
                    || action.CharacterAction > CharacterActionType.FollowUpAttack
                )
                || !IsLivingFieldActor(em, action.Source, battle)
            )
                return false;
            Entity owner = em.GetComponentData<CardOwner>(action.Source).Player;
            if (
                manual
                && (
                    owner != context.ActingPlayer
                    || action.SubmittedByPlayer != owner
                    || (
                        context.ExecutionType == AttackingStageExecutionType.ExtraAction
                        && context.ActingCharacter != action.Source
                    )
                )
            )
                return false;
            if (
                !manual
                && action.SubmittedByPlayer != Entity.Null
                && action.SubmittedByPlayer != owner
            )
                return false;

            if (!Definition(em, action, out definition))
                return false;
            if (definition.ProgramIndex >= 0)
            {
                if (!em.HasComponent<BattleContentRegistry>(battle))
                    return false;
                var registry = em.GetComponentData<BattleContentRegistry>(
                    battle
                ).BattleRegistryReference;
                if (
                    !registry.IsCreated
                    || definition.ProgramIndex >= registry.Value.AbilityPrograms.Length
                )
                    return false;
            }
            if (definition.TargetMode > ActionTargetMode.SingleAlly)
                return false;
            action.TargetMode = definition.TargetMode;
            action.SubmittedByPlayer = owner;
            if (
                definition.EnergyCost > 0
                && (
                    !em.HasComponent<HeldSuperchargedEnergy>(action.Source)
                    || em.GetComponentData<HeldSuperchargedEnergy>(action.Source).Value
                        < definition.EnergyCost
                )
            )
                return false;
            if (
                action.TargetMode == ActionTargetMode.SingleEnemy
                || action.TargetMode == ActionTargetMode.SingleAlly
            )
            {
                Entity target = action.PrimaryTarget;
                if (!IsLivingFieldActor(em, target, battle))
                    return false;
                Entity targetOwner = em.GetComponentData<CardOwner>(target).Player;
                bool ally = targetOwner == owner;
                if (ally != (action.TargetMode == ActionTargetMode.SingleAlly))
                    return false;
                if (
                    manual
                    && action.TargetMode == ActionTargetMode.SingleEnemy
                    && em.HasBuffer<ActionTargetHistory>(contextEntity(em, battle))
                )
                    foreach (
                        var previous in em.GetBuffer<ActionTargetHistory>(contextEntity(em, battle))
                    )
                        if (previous.Source == action.Source && previous.Target == target)
                            return false;
            }
            if (action.TargetMode == ActionTargetMode.Self)
                action.PrimaryTarget = action.Source;
            if (
                action.TargetMode == ActionTargetMode.None
                || action.TargetMode == ActionTargetMode.AllEnemies
            )
                action.PrimaryTarget = Entity.Null;
            return true;
        }

        private static Entity contextEntity(EntityManager em, Entity battle) =>
            em.GetComponentData<AttackingStageExecutionInstance>(battle).Context;

        // Read-only validation shared by queue insertion and UI projection.
        public static bool TryPreparePlan(
            EntityManager em,
            Entity battle,
            Entity player,
            ref PlannedAction action,
            out Entity context,
            out AttackingStageExecutionContext data
        )
        {
            context = Entity.Null;
            data = default;
            if (
                !Healthy(em, battle)
                || em.GetComponentData<BattleState>(battle).Phase != BattlePhase.Planning
                || Archeus.Battle.Systems.Setup.BattlePhaseTransitionSystem.ShouldSkip(
                    em,
                    battle,
                    BattlePhase.Planning
                )
                || em.HasComponent<BattlePlanningCompleteTag>(battle)
                || !em.HasComponent<Archeus.Battle.Snapshots.StageSnapshotStatus>(battle)
                || !em.GetComponentData<Archeus.Battle.Snapshots.StageSnapshotStatus>(
                    battle
                ).IsValid
                || !TryActive(em, battle, out context, out data)
                || data.ActingPlayer != player
                || !em.HasComponent<RemainingActionPoints>(player)
                || em.GetComponentData<RemainingActionPoints>(player).Value <= 0
            )
                return false;
            action.SubmittedByPlayer = player;
            action.Origin = ActionOrigin.PlayerPlanned;
            action.CausingExecutionID = 0;
            action.InheritedSource = Entity.Null;
            action.Interception = default;
            action.Validity = default;
            action.RestrictedAttempt = default;
            if (!Validate(em, battle, data, ref action, true, out _))
                return false;
            var buffer = em.GetBuffer<PlannedAction>(context);
            if (data.ExecutionType == AttackingStageExecutionType.ExtraAction)
                foreach (var existing in buffer)
                    if (existing.Origin == ActionOrigin.PlayerPlanned)
                        return false;
            foreach (var pending in buffer)
                if (
                    action.TargetMode == ActionTargetMode.SingleEnemy
                    && pending.Source == action.Source
                    && pending.PrimaryTarget == action.PrimaryTarget
                )
                    return false;
            return buffer.Length < ActionQueueAlgorithms.MaximumPendingActions;
        }

        public static bool TryPlan(
            EntityManager em,
            Entity battle,
            Entity player,
            PlannedAction action,
            out uint id
        )
        {
            id = 0;
            if (!TryPreparePlan(em, battle, player, ref action, out Entity context, out var data))
                return false;
            var buffer = em.GetBuffer<PlannedAction>(context);
            action.ReservedAP = 1;
            if (
                !TryInsert(
                    em,
                    battle,
                    context,
                    action,
                    buffer.Length,
                    SchedulerFactKind.Enqueued,
                    out id
                )
            )
                return false;
            var ap = em.GetComponentData<RemainingActionPoints>(player);
            ap.Value--;
            em.SetComponentData(player, ap);
            data.RemainingActionPoints = ap.Value;
            em.SetComponentData(context, data);
            return true;
        }

        internal static bool TryInsert(
            EntityManager em,
            Entity battle,
            Entity context,
            PlannedAction action,
            int position,
            SchedulerFactKind fact,
            out uint id,
            bool publish = true
        )
        {
            id = 0;
            if (
                !Healthy(em, battle)
                || !TryActive(em, battle, out Entity active, out _)
                || active != context
                || CausalValidity.State(em, battle, action.Validity) != ValidityState.Valid
            )
                return false;
            var counter = em.GetComponentData<ActionSchedulerCounters>(battle);
            if (counter.NextQueueActionID == 0 || counter.NextQueueActionID == uint.MaxValue)
            {
                Fail(em, battle, SchedulerFailure.IdentityExhausted);
                return false;
            }
            action.QueueActionID = counter.NextQueueActionID;
            action.ContextID = em.GetComponentData<AttackingStageExecutionContext>(
                context
            ).ContextID;
            var storage = new EcsActionQueue(em.GetBuffer<PlannedAction>(context));
            if (
                !ActionQueueAlgorithms.Insert<PlannedAction, EcsActionQueue>(
                    ref storage,
                    action,
                    position
                )
            )
                return false;
            counter.NextQueueActionID++;
            em.SetComponentData(battle, counter);
            id = action.QueueActionID;
            if (publish)
            {
                ActionOrderPublication.Emit(em, battle, fact, action, position: position);
            }
            return true;
        }

        internal static void CancelActorWork(EntityManager em, Entity battle, Entity actor)
        {
            if (!em.HasComponent<ActionSchedulerState>(battle))
                return;

            if (TryActive(em, battle, out Entity context, out _))
            {
                while (AttackingStageExecutionManager.Context(em, context, battle, out var data))
                {
                    var pending = em.GetBuffer<PlannedAction>(context);
                    for (int i = pending.Length - 1; i >= 0; i--)
                    {
                        var action = pending[i];
                        if (action.Source != actor)
                            continue;
                        pending.RemoveAt(i);
                        CancelPendingAction(em, battle, context, action, RefundReservedActionPointsOnDeath);
                    }
                    context = data.ParentContext;
                }
            }

            ActionControlProcessor.RejectActorRequests(em, battle, actor);
            uint issuer = ActionOrderPublication.RuntimeID(em, actor);
            var transitions = em.GetBuffer<PendingContextTransition>(battle);
            for (int i = transitions.Length - 1; i >= 0; i--)
                if (transitions[i].Character == actor || (issuer != 0 && transitions[i].IssuerRuntimeID == issuer))
                    transitions.RemoveAt(i);
            var skips = em.GetBuffer<PendingStageSkip>(battle);
            for (int i = skips.Length - 1; i >= 0; i--)
                if (skips[i].RequestedBy == actor || (issuer != 0 && skips[i].IssuerRuntimeID == issuer))
                    skips.RemoveAt(i);
            var selections = em.GetBuffer<PendingInterruptSelection>(battle);
            for (int i = selections.Length - 1; i >= 0; i--)
                if (selections[i].RequestedBy == actor || (issuer != 0 && selections[i].IssuerRuntimeID == issuer))
                    selections.RemoveAt(i);
        }

        public static bool TryRemove(
            EntityManager em,
            Entity battle,
            Entity context,
            uint id,
            bool refund
        )
        {
            if (
                !Healthy(em, battle)
                || !TryActive(em, battle, out Entity active, out _)
                || active != context
            )
                return false;
            var storage = new EcsActionQueue(em.GetBuffer<PlannedAction>(context));
            if (
                !ActionQueueAlgorithms.Remove<PlannedAction, EcsActionQueue>(
                    ref storage,
                    id,
                    out var removed
                )
            )
                return false;
            CancelPendingAction(em, battle, context, removed, refund);
            return true;
        }

        // Provisional gameplay policy. Keep it separate from queue removal and accounting.
        private const bool RefundReservedActionPointsOnDeath = false;

        private static void CancelPendingAction(EntityManager em, Entity battle, Entity context,
            in PlannedAction removed, bool refund)
        {
            if (refund && removed.Origin == ActionOrigin.PlayerPlanned)
            {
                var data = em.GetComponentData<AttackingStageExecutionContext>(context);
                var ap = em.GetComponentData<RemainingActionPoints>(data.ActingPlayer);
                ap.Value += removed.ReservedAP;
                data.RemainingActionPoints = ap.Value;
                em.SetComponentData(data.ActingPlayer, ap);
                em.SetComponentData(context, data);
            }
            ActionOrderPublication.Emit(
                em,
                battle,
                SchedulerFactKind.Removed,
                removed,
                ActionOutcome.Cancelled
            );
        }
    }
}
