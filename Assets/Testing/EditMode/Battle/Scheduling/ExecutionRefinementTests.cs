using System.Linq;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using static Archeus.Testing.Battle.Scheduling.SimulationLifecycleTests;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class ExecutionRefinementTests
    {
        private static uint ID(SchedulerTestFixture f, Entity entity) => f.EM.GetComponentData<CardRuntimeID>(entity).Value;

        private static PresentationFact[] Facts(SchedulerTestFixture f, PresentationFactType type)
        {
            using var facts = f.EM.GetBuffer<PresentationFact>(f.Battle).ToNativeArray(Allocator.Temp);
            return facts.ToArray().Where(fact => fact.FactType == type).ToArray();
        }

        private static GameplayMemoryVariable Float(string name) => new() { Name = name, Type = GameplayValueType.Float };

        [TestCase(-100, 100)]
        [TestCase(100, -100)]
        public void CompletionReadsTheWholeCustomTallyAndItsYieldDoesNotAdmitAnOrdinaryReaction(
            int tallyPriority, int completionPriority)
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("PushConst 40\nDealFlatDamage\nPushConst 40\nDealFlatDamage\nEnd");
            content.ProgramDefinition(attack).ActionMemory.Add(Float("Tally"));

            int tally = content.Add(BattleEventType.DamageApplied, BattleEventPhase.PostResolution,
                "LoadMemory Action Tally Float\nPushEventValue HealthLost\nAdd\nStoreMemory Action Tally Float\nEnd",
                TriggerOwnerType.Source, tallyPriority);
            content.Behaviour(tally).Triggers[0].Timing = ReactionTiming.DuringSettlement;

            int observer = content.Add(BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "LoadMemory Action Tally Float\nStoreState 0\nSelectTarget Self\nPushConst 3\nHeal Flat\n"
                + "LoadMemory Action Tally Float\nStoreState 1\nPushActionTotal Damage\nStoreState 2\n"
                + "PushActionTotal HealthRestored\nStoreState 3\nEnd", TriggerOwnerType.Source, completionPriority);

            int ordinary = content.Add(BattleEventType.ActionPerformed, BattleEventPhase.PostResolution,
                "SelectTarget AllEnemies\nPushConst 5\nDealFlatDamage\nEnd", TriggerOwnerType.Source, 999);
            int counter = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                "PushRef Source\nSelectReference\nPushConst 300\nDealFlatDamage\nEnd", TriggerOwnerType.Target, 1000);
            // Any is eligible to collect new dead-owner work, but cannot carry this pending
            // ordinary reaction across the death that occurs while it is waiting.
            content.Behaviour(counter).Triggers[0].OwnerLifecycle = OwnerLifecycleRequirement.Any;
            int revive = content.Add(BattleEventType.EntityKilled, BattleEventPhase.PostResolution,
                "PushConst 100\nRevive Flat\nEnd", priority: 10);

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            var other = f.Actor(240, 15, f.Opponent);
            var field = f.EM.GetBuffer<BattleParticipant>(f.Opponent);
            field[1] = new BattleParticipant { Card = other, Position = FieldPosition.AttackingForceSlot1 };
            f.EM.SetComponentData(f.Enemy, new CurrentHealth { Value = 60 });
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = 900 });
            BindAttack(f, attack, f.Toma);
            Attach(f, f.Toma, tally);
            int observation = Attach(f, f.Toma, observer);
            Attach(f, f.Toma, ordinary);
            Attach(f, f.Enemy, counter);
            Attach(f, f.Mei, revive);

            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();

            var memory = f.EM.GetBuffer<BehaviourRuntimeState>(f.Toma)[observation].Memory;
            Assert.That(memory[0], Is.EqualTo(60));
            Assert.That(memory[1], Is.EqualTo(60));
            Assert.That(memory[2], Is.EqualTo(80));
            Assert.That(memory[3], Is.Zero);
            var completionHeal = Facts(f, PresentationFactType.HealingApplied).Single();
            var death = Facts(f, PresentationFactType.EntityKilled).Single();
            var independent = Facts(f, PresentationFactType.DamageApplied)
                .First(fact => fact.FactMetadata.ActionExecutionID == 0);
            Assert.That(completionHeal.FactMetadata.Sequence, Is.GreaterThan(death.FactMetadata.Sequence));
            Assert.That(independent.FactMetadata.Sequence, Is.GreaterThan(completionHeal.FactMetadata.Sequence));
            Assert.That(f.HP(f.Toma), Is.EqualTo(903));
            Assert.That(f.HP(other), Is.EqualTo(995));
            Assert.That(Facts(f, PresentationFactType.EntityRevived), Has.Length.EqualTo(1));
        }

        [Test]
        public void SelfInflictedDeathPreservesCompletionAndExposesCausingActionMemory()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("PushConst 21\nStoreMemory Action Tally Float\n"
                + "SelectTarget Self\nPushConst 1000\nDealFlatDamage\nEnd");
            content.ProgramDefinition(attack).ActionMemory.Add(Float("Tally"));
            int observe = content.Add(BattleEventType.EntityKilled, BattleEventPhase.PostResolution,
                "LoadMemory CausingAction Tally Float\nStoreState 0\nEnd");
            int complete = content.Add(BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "LoadMemory Action Tally Float\nStoreState 0\nEnd");
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            BindAttack(f, attack, f.Toma);
            Attach(f, f.Mei, observe);
            Attach(f, f.Mei, complete);
            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();

            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Toma), Is.True);
            Assert.That(Facts(f, PresentationFactType.ActionCompleted), Has.Length.EqualTo(1));
            var memory = f.EM.GetBuffer<BehaviourRuntimeState>(f.Mei);
            Assert.That(memory[0].Memory[0], Is.EqualTo(21));
            Assert.That(memory[1].Memory[0], Is.EqualTo(21));
        }

        [Test]
        public void AnActionThatFailsValidationHasNoGameplayCompletion()
        {
            using var content = new InterceptionTestContent();
            int observe = content.Add(BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "PushConst 1\nStoreState 0\nEnd");
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, observe);
            f.Plan(f.Toma, f.Enemy);
            f.Commit();
            f.EM.SetComponentEnabled<Dead>(f.Enemy, true);
            f.RunAction();

            Assert.That(Facts(f, PresentationFactType.ActionCompleted), Is.Empty);
            Assert.That(Facts(f, PresentationFactType.ActionFailed), Has.Length.EqualTo(1));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Mei)[0].Memory.Length, Is.Zero);
        }

        [TestCase(ReactionTiming.DuringSettlement, GameplaySourceSelection.Owner)]
        [TestCase(ReactionTiming.AfterExecution, GameplaySourceSelection.Owner)]
        [TestCase(ReactionTiming.DuringSettlement, GameplaySourceSelection.EventSource)]
        [TestCase(ReactionTiming.AfterExecution, GameplaySourceSelection.EventSource)]
        public void AttributionFollowsAuthoredSourceSelectionAcrossReactionTimings(
            ReactionTiming timing, GameplaySourceSelection source)
        {
            using var content = new InterceptionTestContent();
            int reaction = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 1\nDealDamage\nEnd");
            content.Behaviour(reaction).Triggers[0].Timing = timing;
            content.Behaviour(reaction).Triggers[0].GameplaySource = source;
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Toma, reaction);
            f.EM.SetComponentData(f.Harun, new CurrentHealth { Value = 10 });
            Emit(f, new BattleEvent
            {
                Type = BattleEventType.TestEvent, Scope = BattleEventScope.Global, Source = f.Enemy, Target = f.Harun,
            });
            Drain(f);

            var fact = Facts(f, PresentationFactType.DamageApplied).Single();
            Entity expected = source == GameplaySourceSelection.Owner ? f.Toma : f.Enemy;
            Assert.That(fact.FactMetadata.SourceRuntimeID, Is.EqualTo(ID(f, expected)));
            Assert.That(fact.FactPayload.HitPayload.Damage, Is.EqualTo(source == GameplaySourceSelection.Owner ? 20 : 15));
            var death = f.EM.GetComponentData<Dead>(f.Harun).LastDeath;
            Assert.That(death.ResponsibleCharacterID, Is.EqualTo(ID(f, expected)));
            Assert.That(death.CausalSourceID, Is.EqualTo(ID(f, f.Enemy)));
        }

        [Test]
        public void ExistingOperationKeepsItsSourceWhenAnotherCharacterModifiesIt()
        {
            using var content = new InterceptionTestContent();
            int mitigate = content.Add(BattleEventType.DamageFinalised, BattleEventPhase.PreResolution,
                "PushConst 10\nModifyEventValue DamageFinal\nEnd", TriggerOwnerType.Target);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Enemy, mitigate);
            Damage(f, f.Toma, f.Enemy, 100);
            Drain(f);

            var fact = Facts(f, PresentationFactType.DamageApplied).Single();
            Assert.That(fact.FactMetadata.SourceRuntimeID, Is.EqualTo(ID(f, f.Toma)));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(990));
        }

        [TestCase(650, 100, 100)]
        [TestCase(950, 100, 50)]
        [TestCase(1000, 100, 0)]
        public void CommittedHealingSeparatesRequestedActualAndUnappliedAmount(
            float before, float requested, float actual)
        {
            using var content = new InterceptionTestContent();
            int observer = content.Add(BattleEventType.HealingApplied, BattleEventPhase.PostResolution,
                "LoadState 0\nPushEventValue HealthRestored\nAdd\nStoreState 0\nEnd", TriggerOwnerType.Source);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, observer);
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = before });
            Health(f, BattleEventType.HealingRequested, f.Mei, f.Toma, requested);
            Drain(f);

            var fact = Facts(f, PresentationFactType.HealingApplied).Single();
            Assert.That(fact.FactMetadata.SourceRuntimeID, Is.EqualTo(ID(f, f.Mei)));
            Assert.That(fact.FactMetadata.TargetRuntimeID, Is.EqualTo(ID(f, f.Toma)));
            Assert.That(fact.FactPayload.Healing.HealthBefore, Is.EqualTo(before));
            Assert.That(fact.FactPayload.Healing.HealthAfter, Is.EqualTo(before + actual));
            Assert.That(fact.FactPayload.Healing.MaxHealth, Is.EqualTo(1000));
            Assert.That(fact.FactPayload.Healing.Requested, Is.EqualTo(requested));
            Assert.That(fact.FactPayload.Healing.Unapplied, Is.EqualTo(requested - actual));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Mei)[0].Memory[0], Is.EqualTo(actual));
        }

        [Test]
        public void ReactiveHealingUsesHealerAndOrdinaryHealingOfTheDeadCommitsNothing()
        {
            using var content = new InterceptionTestContent();
            int heal = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                "PushConst 6\nHeal Flat\nEnd", TriggerOwnerType.Any);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Toma, heal);
            Damage(f, f.Enemy, f.Toma, 10);
            Drain(f);
            Assert.That(Facts(f, PresentationFactType.HealingApplied).Single().FactMetadata.SourceRuntimeID,
                Is.EqualTo(ID(f, f.Toma)));

            Damage(f, f.Enemy, f.Toma, 1000);
            Drain(f);
            Health(f, BattleEventType.HealingRequested, f.Mei, f.Toma, 10);
            Drain(f);
            Assert.That(Facts(f, PresentationFactType.HealingApplied), Has.Length.EqualTo(1));
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Toma), Is.True);
        }

        [Test]
        public void DirectHealingContributesToActionTotalsAndExposesPerTargetOperationResults()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("SelectTarget Self\nPushConst 60\nHeal Flat\nPushConst 60\nHeal Flat\n"
                + "PushRef Owner\nPushOperationTargetHealthRestored\nStoreMemory Action Restored Float\nEnd");
            content.ProgramDefinition(attack).ActionMemory.Add(Float("Restored"));
            int completion = content.Add(BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "PushActionTotal HealingRequested\nStoreState 0\nPushActionTotal HealthRestored\nStoreState 1\n"
                + "LoadMemory Action Restored Float\nStoreState 2\nEnd", TriggerOwnerType.Source);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            BindAttack(f, attack, f.Toma);
            Attach(f, f.Toma, completion);
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = 900 });
            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();

            var memory = f.EM.GetBuffer<BehaviourRuntimeState>(f.Toma)[0].Memory;
            Assert.That(memory[0], Is.EqualTo(120));
            Assert.That(memory[1], Is.EqualTo(100));
            Assert.That(memory[2], Is.EqualTo(40));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnAuthoredReservationProtectsTheChargeWhileAnUnrelatedTriggerRuns(bool interrupt)
        {
            using var content = new InterceptionTestContent();
            const string program = "LoadMemory Instance Remaining Integer\nPushInt 1\nSub\nStoreMemory Instance Remaining Integer\n"
                + "LoadState 2\nPushConst 1\nAdd\nStoreState 2\n"
                + "SelectTarget Self\nPushConst 5\nHeal Flat\nPushOperationSucceeded\nJumpIfTrue done\n"
                + "LoadMemory Instance Remaining Integer\nPushInt 1\nAdd\nStoreMemory Instance Remaining Integer\ndone:\nEnd";
            int behaviour = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution, program,
                TriggerOwnerType.Target, 0, new EventConditionDefinition
                {
                    Type = ConditionType.MemoryCompare, MemoryVariable = "Remaining", MemoryType = GameplayValueType.Integer,
                    MemoryComparison = MemoryComparison.Greater,
                    MemoryOperand = new GameplayMemoryVariable { Type = GameplayValueType.Integer },
                });
            const string observe = "LoadMemory Instance Remaining Integer\nToFloat\nStoreState 0\n"
                + "LoadState 1\nPushConst 1\nAdd\nStoreState 1\nEnd";
            content.AddTrigger(behaviour, BattleEventType.HealingApplied, BattleEventPhase.PostResolution, observe,
                TriggerOwnerType.Target, 0, new EventConditionDefinition { Type = ConditionType.FromOwnTrigger, ReferenceID = 0 });
            content.AddTrigger(behaviour, BattleEventType.InterruptionOccurred, BattleEventPhase.PostResolution, observe,
                TriggerOwnerType.Target, 0, new EventConditionDefinition
                {
                    Type = ConditionType.InterruptedEventTypeEquals, ReferenceID = (uint)BattleEventType.HealingRequested,
                }, new EventConditionDefinition { Type = ConditionType.FromOwnTrigger, ReferenceID = 0 });
            var definition = content.Behaviour(behaviour);
            foreach (var trigger in definition.Triggers)
                trigger.Timing = ReactionTiming.DuringSettlement;
            definition.Memory.Add(new GameplayMemoryVariable
            {
                Name = "Remaining", Type = GameplayValueType.Integer, IntegerDefault = 1,
            });
            int interceptor = content.Add(BattleEventType.HealingRequested, BattleEventPhase.Interception,
                "TryInterrupt\nEnd", TriggerOwnerType.Target);

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Enemy, behaviour);
            int interceptorOrder = interrupt ? Attach(f, f.Enemy, interceptor) : -1;
            Assert.That(BehaviourRegistration.TryFind(f.EM, f.Enemy, order, out _, out var registration), Is.True);
            uint remaining = StableHash32.HashFromString("Remaining");
            var store = new GameplayMemoryStore(f.EM, f.Battle);
            Damage(f, f.Toma, f.Enemy, 10);
            Damage(f, f.Mei, f.Enemy, 10);
            Drain(f);

            // Both damage requests collect before either runs. Their live guard
            // sees the reservation, while the result observer is free to run.
            var observed = f.EM.GetBuffer<BehaviourRuntimeState>(f.Enemy)[0].Memory;
            Assert.That(observed[0], Is.Zero, "The nested observer sees the held reservation.");
            Assert.That(observed[1], Is.EqualTo(1), "The nested observer ran once.");
            Assert.That(observed[2], Is.EqualTo(1), "Only one invocation attempted to spend the charge.");
            Assert.That(Facts(f, PresentationFactType.HealingApplied), Has.Length.EqualTo(interrupt ? 0 : 1));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(interrupt ? 980 : 985));
            Assert.That(store.TryRead(registration.MemoryScope, remaining, GameplayValueType.Integer, 0, false,
                out var available, out _), Is.True);
            Assert.That(available.Integer, Is.EqualTo(interrupt ? 1 : 0));

            if (interrupt)
            {
                Assert.That(BehaviourRegistration.SetEnabled(f.EM, f.Enemy, interceptorOrder, false), Is.True);
                Damage(f, f.Toma, f.Enemy, 10);
                Drain(f);
                Assert.That(Facts(f, PresentationFactType.HealingApplied), Has.Length.EqualTo(1));
                Assert.That(store.TryRead(registration.MemoryScope, remaining, GameplayValueType.Integer, 0, false,
                    out available, out _), Is.True);
                Assert.That(available.Integer, Is.Zero);
            }
        }
    }
}
