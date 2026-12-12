using System.Linq;
using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class SimulationLifecycleTests
    {
        private const string Count = "LoadState 0\nPushConst 1\nAdd\nStoreState 0\nEnd";

        internal static int Attach(SchedulerTestFixture fixture, Entity owner, int definition, BehaviourOrigin origin = default)
        {
            if (!fixture.EM.HasBuffer<BehaviourReference>(owner))
                fixture.EM.AddBuffer<BehaviourReference>(owner);
            return BehaviourRegistration.Register(fixture.EM, fixture.Battle, owner, definition, origin);
        }

        internal static void BindAttack(SchedulerTestFixture f, int program, Entity owner,
            ActionTargetMode mode = ActionTargetMode.SingleEnemy)
        {
            if (!f.EM.HasBuffer<ActionProgramBinding>(owner))
                f.EM.AddBuffer<ActionProgramBinding>(owner);
            f.EM.GetBuffer<ActionProgramBinding>(owner).Add(new ActionProgramBinding
            {
                ProgramIndex = program, Type = CharacterActionType.NormalAttack,
                DefinitionID = 82511, TargetMode = mode,
            });
        }

        internal static void Emit(SchedulerTestFixture fixture, BattleEvent evt)
        {
            var counter = fixture.EM.GetComponentData<Archeus.Battle.Components.Core.BattleEventGroupIDCounter>(fixture.Battle);
            evt.StructuralData = new EventStructuralData { GroupID = counter.NextID++ };
            fixture.EM.SetComponentData(fixture.Battle, counter);
            fixture.EM.GetBuffer<BattleEvent>(fixture.Battle).Add(evt);
        }

        internal static void Drain(SchedulerTestFixture fixture)
        {
            fixture.Events.Update(fixture.World.Unmanaged);
            Assert.That(ActionQueueService.Healthy(fixture.EM, fixture.Battle), Is.True);
            Assert.That(ActionQueueService.IsSettled(fixture.EM, fixture.Battle), Is.True);
        }

        internal static void Damage(SchedulerTestFixture fixture, Entity source, Entity target, float amount) =>
            Emit(fixture, new BattleEvent
            {
                Type = BattleEventType.DamageRequested,
                Scope = BattleEventScope.Targeted,
                Source = source,
                Target = target,
                Payload = new EventPayload { Damage = new DamagePayload { IsFlat = true, BaseDamage = amount } },
            });

        internal static void Health(SchedulerTestFixture fixture, BattleEventType type, Entity source,
            Entity target, float amount, bool fraction = false) =>
            Emit(fixture, new BattleEvent
            {
                Type = type,
                Scope = BattleEventScope.Targeted,
                Source = source,
                Target = target,
                Payload = new EventPayload
                {
                    Lifecycle = new LifecyclePayload { Health = amount, HealthIsFraction = fraction },
                },
            });

        private static PresentationFact[] Facts(SchedulerTestFixture fixture, PresentationFactType type)
        {
            using var all = fixture.EM.GetBuffer<PresentationFact>(fixture.Battle).ToNativeArray(Allocator.Temp);
            return all.ToArray().Where(fact => fact.FactType == type).ToArray();
        }

        [Test]
        public void MultiHitActionFinishesAllInstructionsBeforeOneCommittedDeath()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program(string.Concat(Enumerable.Repeat(
                "SelectTarget AllEnemies\nPushConst 40\nDealFlatDamage\n", 5))
                + "SelectTarget Self\nPushConst 3\nPushConst 1\nApplyEffect Attention\nEnd");
            int revenge = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                "PushRef Source\nSelectReference\nPushConst 500\nDealFlatDamage\nEnd", TriggerOwnerType.Target);
            int witness = content.Add(BattleEventType.EntityKilled, BattleEventPhase.PostResolution, Count);
            int completion = content.Add(BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "PushActionTotal Damage\nStoreState 0\nPushActionTotal HealthLost\nStoreState 1\nEnd", TriggerOwnerType.Source);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            BindAttack(f, attack, f.Toma, ActionTargetMode.AllEnemies);
            Attach(f, f.Enemy, revenge);
            Attach(f, f.Mei, witness);
            Attach(f, f.Toma, completion);
            f.EM.SetComponentData(f.Enemy, new CurrentHealth { Value = 100 });

            f.Plan(f.Toma, Entity.Null, definitionID: 82511);
            f.Commit();
            f.RunAction();

            var hits = Facts(f, PresentationFactType.DamageApplied);
            Assert.That(hits.Select(x => x.FactPayload.HitPayload.HealthAfter), Is.EqualTo(new[] { 60f, 20f, 0f, 0f, 0f }));
            Assert.That(hits.Select(x => x.FactMetadata.HitIndex), Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));
            var death = Facts(f, PresentationFactType.EntityKilled).Single();
            Assert.That(death.FactMetadata.Sequence, Is.GreaterThan(hits.Last().FactMetadata.Sequence));
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.True);
            Assert.That(BattlefieldQueries.IsOnField(f.EM, f.Enemy, f.Opponent), Is.False);
            Assert.That(f.EM.Exists(f.Enemy), Is.True);
            Assert.That(f.EM.GetComponentData<CardRuntimeID>(f.Enemy).Value, Is.EqualTo(200));
            Assert.That(f.EM.GetComponentData<Dead>(f.Enemy).LastDeath.CausingAction.ActionExecutionID,
                Is.EqualTo(hits[0].FactMetadata.ActionExecutionID));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Toma).Length, Is.EqualTo(1));
            Assert.That(f.HP(f.Toma), Is.EqualTo(1000));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Mei)[0].Memory[0], Is.EqualTo(1));
            var totals = f.EM.GetBuffer<BehaviourRuntimeState>(f.Toma)[0].Memory;
            Assert.That(totals[0], Is.EqualTo(200));
            Assert.That(totals[1], Is.EqualTo(100));
            Assert.That(f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome, Is.EqualTo(ActionOutcome.Completed));
            Assert.That(ActionQueueService.IsSettled(f.EM, f.Battle), Is.True);
        }

        [Test]
        public void PreventionUsesTheNormalOperationPipelineAndCommitsNoDeath()
        {
            using var content = new InterceptionTestContent();
            int prevention = content.Add(BattleEventType.DeathRequested, BattleEventPhase.PreResolution,
                "PushConst 1\nHeal Flat\nPushOperationSucceeded\nJumpIfFalse end\nPushConst 1\nStoreState 0\nend:\nEnd",
                TriggerOwnerType.Target);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Enemy, prevention);

            Damage(f, Entity.Null, f.Enemy, 1000);
            Drain(f);

            Assert.That(f.HP(f.Enemy), Is.EqualTo(1));
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.False);
            Assert.That(Facts(f, PresentationFactType.EntityKilled), Is.Empty);
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Enemy)[0].Memory[0], Is.EqualTo(1));
            Assert.That(BattlefieldQueries.IsLivingCombatant(f.EM, f.Enemy, f.Battle), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StandaloneFatalDamagePreservesSelfOrAllyAttribution(bool self)
        {
            using var f = new SchedulerTestFixture(false);
            Entity source = self ? f.Toma : f.Mei;
            Damage(f, source, f.Toma, 1000);
            Damage(f, f.Harun, f.Toma, 1000);
            Drain(f);

            var death = f.EM.GetComponentData<Dead>(f.Toma).LastDeath;
            Assert.That(death.DeathOrdinal, Is.EqualTo(1));
            Assert.That(death.ResponsibleCharacterID, Is.EqualTo(f.EM.GetComponentData<CardRuntimeID>(source).Value));
            Assert.That(death.CausingOperationID, Is.Not.Zero);
            Assert.That(death.CausingAction.ActionExecutionID, Is.Zero);
            Assert.That(Facts(f, PresentationFactType.EntityKilled).Length, Is.EqualTo(1));
        }

        [Test]
        public void SimultaneousDeathsCommitInStableOrderBeforeAnyDeathReaction()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("PushConst 2000\nDealFlatDamage\nEnd");
            // If this reaction ran between deaths its healing could still save the second target.
            int reaction = content.Add(BattleEventType.EntityKilled, BattleEventPhase.PostResolution,
                "SelectTarget AllEnemies\nPushConst 20\nHeal Flat\nEnd");
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Entity lower = f.Actor(199, 10, f.Opponent);
            Entity higher = f.Actor(333, 10, f.Opponent);
            Attach(f, f.Mei, reaction);
            BindAttack(f, attack, f.Toma, ActionTargetMode.AllEnemies);
            f.Plan(f.Toma, Entity.Null, definitionID: 82511);
            f.Commit();
            f.RunAction();

            Assert.That(Facts(f, PresentationFactType.EntityKilled).Select(x => x.FactMetadata.TargetRuntimeID),
                Is.EqualTo(new uint[] { 199, 200, 333 }));
            Assert.That(CharacterLifecycle.IsDead(f.EM, lower), Is.True);
            Assert.That(CharacterLifecycle.IsDead(f.EM, higher), Is.True);
        }

        [Test]
        public void ACommittedDeathReactionCanStillRunAfterAnotherReactionRevivesItsOwner()
        {
            using var content = new InterceptionTestContent();
            int raise = content.Add(BattleEventType.EntityKilled, BattleEventPhase.PostResolution,
                "PushConst 0.25\nRevive FractionOfMax\nEnd", priority: 10);
            int last = content.Add(BattleEventType.EntityKilled, BattleEventPhase.PostResolution,
                "PushRef ResponsibleCharacter\nSelectReference\nPushConst 40\nDealFlatDamage\nEnd",
                TriggerOwnerType.Target);
            content.Behaviour(last).Triggers[0].OwnerLifecycle = OwnerLifecycleRequirement.OwnCommittedDeath;
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, raise);
            Attach(f, f.Enemy, last);

            Damage(f, f.Toma, f.Enemy, 1000);
            Drain(f);

            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.False);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(250));
            Assert.That(f.HP(f.Toma), Is.EqualTo(960));
            Assert.That(Facts(f, PresentationFactType.DamageApplied).Last().FactMetadata.SourceRuntimeID, Is.EqualTo(200));
            Assert.That(BattlefieldQueries.IsLivingCombatant(f.EM, f.Enemy, f.Battle), Is.True);
            Assert.That(Facts(f, PresentationFactType.EntityKilled).Length, Is.EqualTo(1));
            Assert.That(Facts(f, PresentationFactType.EntityRevived).Length, Is.EqualTo(1));
        }

        [Test]
        public void SelfRevivalAndDeadOnlyTriggersPreserveInstanceState()
        {
            using var content = new InterceptionTestContent();
            int ordinary = content.Add(BattleEventType.TurnStarted, BattleEventPhase.PostResolution, Count);
            int deadOnly = content.Add(BattleEventType.TurnStarted, BattleEventPhase.PostResolution,
                "SelectTarget Self\nPushConst 10\nRevive Flat\n" + Count);
            content.Behaviour(deadOnly).Triggers[0].OwnerLifecycle = OwnerLifecycleRequirement.Dead;
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Enemy, ordinary);
            Attach(f, f.Enemy, deadOnly);
            Damage(f, f.Toma, f.Enemy, 1000);
            Drain(f);
            Emit(f, new BattleEvent { Type = BattleEventType.TurnStarted, Scope = BattleEventScope.Global });
            Drain(f);

            var state = f.EM.GetBuffer<BehaviourRuntimeState>(f.Enemy);
            Assert.That(state[0].Memory.Length, Is.Zero);
            Assert.That(state[1].Memory[0], Is.EqualTo(1));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(10));
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.False);
        }

        [Test]
        public void DeathCancelsPendingActorWorkBeforeRevivalAndIndependentWorkSurvives()
        {
            using var f = new SchedulerTestFixture(false);
            var field = f.EM.GetBuffer<BattleParticipant>(f.Player);
            for (int i = 0; i < field.Length; i++)
                if (field[i].Card == f.Toma)
                    field[i] = new BattleParticipant { Card = f.Toma, Position = FieldPosition.AttackingForceSlot1 };
            f.Plan(f.Toma, f.Enemy);
            f.Plan(f.Mei, f.Enemy);
            f.Commit();
            f.Apply(f.Control(ActionControlKind.ExtraTurn, f.Toma));
            Assert.That(f.EM.GetBuffer<PendingContextTransition>(f.Battle).Length, Is.EqualTo(1));

            Damage(f, f.Enemy, f.Toma, 1000);
            Damage(f, f.Toma, f.Enemy, 400);
            Health(f, BattleEventType.HealingRequested, f.Mei, f.Toma, 900);
            Health(f, BattleEventType.RevivalRequested, f.Mei, f.Toma, 250);
            Health(f, BattleEventType.RevivalRequested, f.Harun, f.Toma, 100);
            Damage(f, f.Harun, f.Enemy, 7);
            Drain(f);

            Assert.That(f.HP(f.Toma), Is.EqualTo(250));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(993));
            Assert.That(Facts(f, PresentationFactType.EntityRevived).Length, Is.EqualTo(1));
            Assert.That(f.EM.GetBuffer<PendingContextTransition>(f.Battle).Length, Is.Zero);
            var queue = f.EM.GetBuffer<PlannedAction>(f.Context);
            Assert.That(queue.Length, Is.EqualTo(1));
            Assert.That(queue[0].Source, Is.EqualTo(f.Mei));
        }

        [Test]
        public void OccupiedOriginalSlotLeavesTheCharacterDeadUntilTheSlotIsAvailable()
        {
            using var f = new SchedulerTestFixture(false);
            Damage(f, f.Toma, f.Enemy, 1000);
            Drain(f);
            var replacement = f.Actor(501, 20, f.Opponent);
            Health(f, BattleEventType.RevivalRequested, f.Mei, f.Enemy, 100);
            Drain(f);
            Assert.That(Facts(f, PresentationFactType.EntityRevived), Is.Empty);
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.True);

            var field = f.EM.GetBuffer<BattleParticipant>(f.Opponent);
            Assert.That(field[0].Card, Is.EqualTo(replacement));
            field.RemoveAt(0);
            Health(f, BattleEventType.RevivalRequested, f.Mei, f.Enemy, 100);
            Drain(f);
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.False);
            Assert.That(BattlefieldQueries.IsLivingCombatant(f.EM, f.Enemy, f.Battle), Is.True);
        }
    }
}
