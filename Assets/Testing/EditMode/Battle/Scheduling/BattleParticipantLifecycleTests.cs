using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Snapshots;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class BattleParticipantLifecycleTests
    {
        private static Entity AddHandCharacter(
            SchedulerTestFixture f,
            Entity player,
            uint id,
            HandPosition position = default
        )
        {
            Entity card = f.Actor(id, 10, player);
            var participants = f.EM.GetBuffer<BattleParticipant>(player);
            for (int i = participants.Length - 1; i >= 0; i--)
                if (participants[i].Card == card)
                    participants.RemoveAt(i);
            f.EM.GetBuffer<HandCard>(player).Add(new HandCard { Card = card, Position = position });
            return card;
        }

        private static void Deploy(SchedulerTestFixture f, Entity player, Entity card)
        {
            var hand = f.EM.GetBuffer<HandCard>(player);
            var participants = f.EM.GetBuffer<BattleParticipant>(player);
            Assert.That(
                CardZoneResolver.TryDeployCard(
                    card,
                    FieldPosition.AttackingForceSlot1,
                    ref hand,
                    ref participants
                ),
                Is.True
            );
        }

        private static Entity AddSkill(SchedulerTestFixture f, Entity player, uint id)
        {
            // Give a skill health deliberately: type, not component absence, must exclude it.
            Entity skill = f.Snapshot.CreateCard(id);
            f.EM.SetComponentData(skill, new CardOwner { Player = player });
            f.EM.AddComponent<SkillTag>(skill);
            if (f.EM.HasComponent<CharacterTag>(skill))
                f.EM.RemoveComponent<CharacterTag>(skill);
            if (f.EM.HasComponent<BattleSideAssignment>(skill))
                f.EM.SetComponentData(skill, f.EM.GetComponentData<BattleSideAssignment>(player));
            else
                f.EM.AddComponentData(skill, f.EM.GetComponentData<BattleSideAssignment>(player));
            f.EM.GetBuffer<BattleParticipant>(player)
                .Add(new BattleParticipant { Card = skill, Position = FieldPosition.SkillSlot1 });
            return skill;
        }

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void DeployRetreatAndSnapshotRestoreUseOneMembershipSource(BattleSide side)
        {
            using var f = new SchedulerTestFixture(false);
            Entity player = side == BattleSide.SideA ? f.Player : f.Opponent;
            Entity card = AddHandCharacter(f, player, 300);
            var snapshot = BattleStateSnapshot.Capture(f.EM, f.Battle);
            Assert.That(f.EM.HasBuffer<BattleParticipant>(f.Battle), Is.False);
            Assert.That(BattlefieldQueries.IsParticipant(f.EM, card, f.Battle), Is.False);
            Deploy(f, player, card);
            Assert.That(BattlefieldQueries.IsLivingCombatant(f.EM, card, f.Battle), Is.True);
            var hand = f.EM.GetBuffer<HandCard>(player);
            var participants = f.EM.GetBuffer<BattleParticipant>(player);
            Assert.That(
                CardZoneResolver.TryDeployCard(
                    card,
                    FieldPosition.AttackingForceSlot2,
                    ref hand,
                    ref participants
                ),
                Is.False
            );
            Assert.That(
                CardZoneResolver.TryRetreatCard(card, ref participants, ref hand, 4),
                Is.True
            );
            Assert.That(BattlefieldQueries.IsParticipant(f.EM, card, f.Battle), Is.False);
            Deploy(f, player, card);
            snapshot.Restore(f.EM);
            Assert.That(BattlefieldQueries.IsParticipant(f.EM, card, f.Battle), Is.False);
            Assert.That(f.EM.GetBuffer<HandCard>(player)[0].Card, Is.EqualTo(card));
        }

        [TestCase(BattleSide.SideA)]
        [TestCase(BattleSide.SideB)]
        public void TeamSelectionFiltersTypeHealthZoneAndBattleAndSortsByRuntimeID(BattleSide side)
        {
            using var f = new SchedulerTestFixture(false);
            Entity source = side == BattleSide.SideA ? f.Mei : f.Enemy;
            Entity enemy = side == BattleSide.SideA ? f.Opponent : f.Player;
            Entity deployed = f.Actor(350, 10, enemy);
            Entity earlier = f.Actor(300, 10, enemy);
            Entity dead = f.Actor(301, 10, enemy);
            f.EM.SetComponentData(dead, new CurrentHealth { Value = 0 });
            Entity hand = AddHandCharacter(f, enemy, 302);
            Entity skill = AddSkill(f, enemy, 303);
            Entity foreign = f.Actor(304, 10, enemy);
            Entity otherBattle = f.EM.CreateEntity();
            f.EM.SetComponentData(foreign, new OwnedBattle { Battle = otherBattle });
            // Duplicate occupancy must never produce duplicate damage targets.
            f.EM.GetBuffer<BattleParticipant>(enemy)
                .Add(new BattleParticipant { Card = deployed });
            var targets = new FixedList512Bytes<Entity>();
            Assert.That(
                BattlefieldQueries.TryCollectLivingCombatants(
                    f.EM,
                    f.Battle,
                    source,
                    false,
                    ref targets
                ),
                Is.True
            );
            var result = new Entity[targets.Length];
            for (int i = 0; i < targets.Length; i++)
                result[i] = targets[i];
            Assert.That(result, Has.Member(deployed));
            Assert.That(result, Has.Member(earlier));

            Assert.That(result, Has.No.Member(dead));
            Assert.That(result, Has.No.Member(hand));
            Assert.That(result, Has.No.Member(skill));
            Assert.That(result, Has.No.Member(foreign));
            Assert.That(result, Has.No.Member(source));
            Assert.That(BattlefieldQueries.IsFieldSkill(f.EM, skill, f.Battle), Is.True);
            Assert.That(BattlefieldQueries.IsLivingCombatant(f.EM, skill, f.Battle), Is.False);
            Assert.That(
                ActionQueueService.IsLivingFieldActor(f.EM, skill, f.Battle),
                Is.False,
                "The scheduler must use the same explicit type guard."
            );
            for (int i = 1; i < targets.Length; i++)
                Assert.That(
                    f.EM.GetComponentData<CardRuntimeID>(targets[i]).Value,
                    Is.GreaterThan(f.EM.GetComponentData<CardRuntimeID>(targets[i - 1]).Value)
                );
            var frame = new AbilityExecutionFrame { BehaviourOwner = source };
            var context = new AbilityExecutionContext { Entities = f.EM, Battle = f.Battle };
            AbilityInterpreterTooling.SelectTargets(
                ref frame,
                ref context,
                TargetSelectionType.AllEnemies
            );
            Assert.That(frame.Faulted, Is.False);
            Assert.That(frame.Targets.Length, Is.EqualTo(targets.Length));
            for (int i = 0; i < targets.Length; i++)
                Assert.That(frame.Targets[i], Is.EqualTo(targets[i]));
            AbilityInterpreterTooling.SelectTargets(
                ref frame,
                ref context,
                TargetSelectionType.AllAllies
            );
            Assert.That(frame.Faulted, Is.False);
            bool foundSource = false;
            foreach (Entity ally in frame.Targets)
            {
                Assert.That(
                    f.EM.GetComponentData<CardOwner>(ally).Player,
                    Is.EqualTo(f.EM.GetComponentData<CardOwner>(source).Player)
                );
                foundSource |= ally == source;
            }
            Assert.That(foundSource, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ActualAoEDamageHitsDeployedCharactersButNotHandOrSkill(bool explicitVMSelection)
        {
            using var f = new SchedulerTestFixture(false);
            Entity deployed = AddHandCharacter(f, f.Opponent, 300);
            Entity hand = AddHandCharacter(f, f.Opponent, 301, (HandPosition)1);
            Deploy(f, f.Opponent, deployed);
            Entity skill = AddSkill(f, f.Opponent, 302);
            f.EM.AddBuffer<ActionProgramBinding>(f.Mei)
                .Add(
                    new ActionProgramBinding
                    {
                        Type = CharacterActionType.NormalAttack,
                        DefinitionID = 9,
                        ProgramIndex = explicitVMSelection ? 5 : 3,
                        TargetMode = explicitVMSelection
                            ? ActionTargetMode.SingleEnemy
                            : ActionTargetMode.AllEnemies,
                    }
                );
            float enemyHP = f.HP(f.Enemy),
                deployedHP = f.HP(deployed),
                handHP = f.HP(hand),
                skillHP = f.HP(skill);
            f.Plan(f.Mei, explicitVMSelection ? f.Enemy : Entity.Null, definitionID: 9);
            f.Commit();
            f.RunAction();
            Assert.That(f.HP(f.Enemy), Is.LessThan(enemyHP));
            Assert.That(f.HP(deployed), Is.LessThan(deployedHP));
            Assert.That(f.HP(hand), Is.EqualTo(handHP));
            Assert.That(f.HP(skill), Is.EqualTo(skillHP));
        }
    }
}
