using System;
using System.Collections.Generic;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Runtime;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Scheduling
{
    public static class PlanningActionPublication
    {
        public static PlanningActionOffer[] Capture(EntityManager em, Entity battle)
        {
            if (
                !em.HasComponent<BattleState>(battle)
                || em.GetComponentData<BattleState>(battle).Phase != BattlePhase.Planning
                || !ActionQueueService.TryActive(em, battle, out _, out var context)
                || !em.Exists(context.ActingPlayer)
                || !em.HasBuffer<BattleParticipant>(context.ActingPlayer)
            )
                return Array.Empty<PlanningActionOffer>();

            Entity player = context.ActingPlayer;
            var allyTargets = new FixedList512Bytes<Entity>();
            var enemyTargets = new FixedList512Bytes<Entity>();
            if (
                !BattlefieldQueries.TryCollectLivingCombatantsForPlayer(
                    em,
                    battle,
                    player,
                    true,
                    ref allyTargets
                )
                || !BattlefieldQueries.TryCollectLivingCombatantsForPlayer(
                    em,
                    battle,
                    player,
                    false,
                    ref enemyTargets
                )
            )
                return Array.Empty<PlanningActionOffer>();
            var allies = new List<Entity>(allyTargets.Length);
            var enemies = new List<Entity>(enemyTargets.Length);
            foreach (Entity ally in allyTargets)
                allies.Add(ally);
            foreach (Entity enemy in enemyTargets)
                enemies.Add(enemy);
            var offers = new List<PlanningActionOffer>();
            foreach (Entity actor in allies)
            {
                if (!ActionQueueService.MeetsLeadActionRestriction(em, actor, battle))
                    continue;
                if (
                    context.ExecutionType == AttackingStageExecutionType.ExtraAction
                    && context.ActingCharacter != actor
                )
                    continue;

                bool normal = false,
                    supercharged = false;
                if (em.HasBuffer<ActionProgramBinding>(actor))
                    foreach (var binding in em.GetBuffer<ActionProgramBinding>(actor))
                    {
                        normal |= binding.Type == CharacterActionType.NormalAttack;
                        supercharged |= binding.Type == CharacterActionType.SuperchargedAttack;
                        if (IsQueuedManualType(binding.Type))
                            AddOffer(
                                em,
                                battle,
                                player,
                                actor,
                                binding.Type,
                                binding.DefinitionID,
                                allies,
                                enemies,
                                offers
                            );
                    }
                // Retain fallback for unconverted characters, but never alongside an authored type.
                if (!normal)
                    AddOffer(
                        em,
                        battle,
                        player,
                        actor,
                        CharacterActionType.NormalAttack,
                        0,
                        allies,
                        enemies,
                        offers
                    );
                if (!supercharged)
                    AddOffer(
                        em,
                        battle,
                        player,
                        actor,
                        CharacterActionType.SuperchargedAttack,
                        0,
                        allies,
                        enemies,
                        offers
                    );
            }
            offers.Sort(
                (a, b) =>
                {
                    int c = a.SourceRuntimeID.CompareTo(b.SourceRuntimeID);
                    if (c != 0)
                        return c;
                    c = a.ActionType.CompareTo(b.ActionType);
                    return c != 0 ? c : a.DefinitionID.CompareTo(b.DefinitionID);
                }
            );
            return offers.ToArray();
        }

        private static bool IsQueuedManualType(CharacterActionType type) =>
            type == CharacterActionType.NormalAttack
            || type == CharacterActionType.SuperchargedAttack
            || type == CharacterActionType.FinalTrumpSkill;

        private static List<Entity> LivingField(EntityManager em, Entity battle, Entity player)
        {
            var result = new List<Entity>();
            if (!em.Exists(player) || !em.HasBuffer<BattleParticipant>(player))
                return result;
            foreach (var slot in em.GetBuffer<BattleParticipant>(player))
                if (ActionQueueService.IsLivingFieldActor(em, slot.Card, battle))
                    result.Add(slot.Card);
            return result;
        }

        private static void AddOffer(
            EntityManager em,
            Entity battle,
            Entity player,
            Entity actor,
            CharacterActionType type,
            uint definitionID,
            List<Entity> allies,
            List<Entity> enemies,
            List<PlanningActionOffer> output
        )
        {
            if (
                em.HasComponent<ActionEligibility>(actor)
                && (
                    em.GetComponentData<ActionEligibility>(actor).ManualMask
                    & ActionEligibility.Mask(type)
                ) == 0
            )
                return;
            var action = new PlannedAction
            {
                ActionType = PlannedActionType.CharacterAction,
                CharacterAction = type,
                DefinitionID = definitionID,
                Source = actor,
            };
            if (!ActionQueueService.Definition(em, action, out var definition))
                return;
            var offer = new PlanningActionOffer
            {
                SourceRuntimeID = ActionOrderPublication.RuntimeID(em, actor),
                DefinitionID = definitionID,
                ActionType = type,
                TargetMode = definition.TargetMode,
                EnergyCost = definition.EnergyCost,
            };
            if (offer.SourceRuntimeID == 0)
                return;
            if (offer.RequiresPrimaryTarget)
            {
                var eligible = new List<uint>();
                foreach (
                    Entity target in definition.TargetMode == ActionTargetMode.SingleEnemy
                        ? enemies
                        : allies
                )
                {
                    action.PrimaryTarget = target;
                    var candidate = action;
                    if (
                        ActionQueueService.TryPreparePlan(
                            em,
                            battle,
                            player,
                            ref candidate,
                            out _,
                            out _
                        )
                    )
                        eligible.Add(ActionOrderPublication.RuntimeID(em, target));
                }
                eligible.Sort();
                offer.EligibleTargets = eligible.ToArray();
                offer.Enabled = eligible.Count != 0;
            }
            else
            {
                action.PrimaryTarget =
                    definition.TargetMode == ActionTargetMode.Self ? actor : Entity.Null;
                offer.Enabled = ActionQueueService.TryPreparePlan(
                    em,
                    battle,
                    player,
                    ref action,
                    out _,
                    out _
                );
                // Visual target set only; the scheduler still resolves AoE at execution time.
                if (definition.TargetMode == ActionTargetMode.AllEnemies)
                {
                    var ids = new List<uint>();
                    foreach (var enemy in enemies)
                        ids.Add(ActionOrderPublication.RuntimeID(em, enemy));
                    ids.Sort();
                    offer.EligibleTargets = ids.ToArray();
                }
                else if (definition.TargetMode == ActionTargetMode.Self)
                    offer.EligibleTargets = new[] { offer.SourceRuntimeID };
            }
            output.Add(offer);
        }
    }
}
