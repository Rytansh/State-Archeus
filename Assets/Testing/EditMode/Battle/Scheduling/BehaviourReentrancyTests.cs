using System.Linq;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Scheduling;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using static Archeus.Testing.Battle.Scheduling.SimulationLifecycleTests;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class BehaviourReentrancyTests
    {
        private const string Spend = "LoadMemory Instance Charges Integer\nPushInt 1\nSub\nStoreMemory Instance Charges Integer\n";

        private static string AppendTrace(int digit) =>
            $"LoadMemory Instance Trace Integer\nPushInt 10\nMul\nPushInt {digit}\nAdd\nStoreMemory Instance Trace Integer\n";

        private static GameplayMemoryVariable Integer(string name, int value = 0) =>
            new() { Name = name, Type = GameplayValueType.Integer, IntegerDefault = value };

        private static EventConditionDefinition Memory(string name, MemoryComparison comparison, int operand) =>
            new()
            {
                Type = ConditionType.MemoryCompare, MemoryVariable = name, MemoryType = GameplayValueType.Integer,
                MemoryComparison = comparison, MemoryOperand = Integer(name, operand),
            };

        private static EventConditionDefinition FromTrigger(uint trigger) =>
            new() { Type = ConditionType.FromOwnTrigger, ReferenceID = trigger };

        private static GameplayValue Read(SchedulerTestFixture f, Entity owner, int order, string name,
            GameplayValueType type = GameplayValueType.Integer)
        {
            Assert.That(BehaviourRegistration.TryFind(f.EM, owner, order, out _, out var registration), Is.True);
            var store = new GameplayMemoryStore(f.EM, f.Battle);
            Assert.That(store.TryRead(registration.MemoryScope, StableHash32.HashFromString(name), type, 0, false,
                out var value, out _), Is.True);
            return value;
        }

        private static PresentationFact[] Facts(SchedulerTestFixture f, PresentationFactType type)
        {
            using var facts = f.EM.GetBuffer<PresentationFact>(f.Battle).ToNativeArray(Allocator.Temp);
            return facts.ToArray().Where(fact => fact.FactType == type).ToArray();
        }

        private static void Signal(SchedulerTestFixture f, BattleEventType type, Entity source, Entity target) =>
            Emit(f, new BattleEvent { Type = type, Source = source, Target = target, Scope = BattleEventScope.Targeted });

        [Test]
        public void ThreeTriggersSettleInsideOutAndKeepTheirInvocationStateIndependent()
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 4\nStoreState 0\nPushInt 11\nStoreMemory Local Saved Integer\nPushInt 7\n"
                + "PushConst 10\nDealFlatDamage\nLoadMemory Local Saved Integer\nAdd\nStoreMemory Instance Outer Integer\n"
                + "LoadState 0\nStoreState 1\n" + AppendTrace(4)
                + "PushConst 3\nDealFlatDamage\nEnd", TriggerOwnerType.Source);
            int outer = content.ProgramCount - 1;
            int middle = content.AddTrigger(definition, BattleEventType.DamageApplied, BattleEventPhase.PostResolution,
                AppendTrace(1) + "PushConst 9\nStoreState 0\nPushInt 22\nStoreMemory Local Saved Integer\nPushInt 8\n"
                + "SelectTarget Self\nPushConst 4\nHeal Flat\nLoadMemory Local Saved Integer\nAdd\n"
                + "StoreMemory Instance Middle Integer\n" + AppendTrace(3) + "PushConst 1\nHeal Flat\nEnd",
                TriggerOwnerType.Source, 0, FromTrigger(0),
                new EventConditionDefinition { Type = ConditionType.DamageAbove, Value = 6 });
            int inner = content.AddTrigger(definition, BattleEventType.HealingApplied, BattleEventPhase.PostResolution,
                "LoadMemory Local Saved Integer\nStoreMemory Instance InnerDefault Integer\n"
                + "PushInt 33\nStoreMemory Local Saved Integer\nPushInt 9\nLoadMemory Local Saved Integer\nAdd\n"
                + "StoreMemory Instance Inner Integer\n" + AppendTrace(2)
                + "SelectTarget AllEnemies\nPushConst 2\nDealFlatDamage\nEnd",
                TriggerOwnerType.Source, 0, FromTrigger(1), Memory("Trace", MemoryComparison.Equal, 1));
            var authored = content.Behaviour(definition);
            authored.Triggers[1].Timing = ReactionTiming.DuringSettlement;
            authored.Triggers[2].Timing = ReactionTiming.DuringSettlement;
            foreach (string slot in new[] { "Trace", "Outer", "Middle", "Inner", "InnerDefault" })
                authored.Memory.Add(Integer(slot));
            foreach (int program in new[] { outer, middle, inner })
                content.ProgramDefinition(program).InvocationMemory.Add(Integer("Saved", 5));

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Toma, definition);
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = 900 });
            Signal(f, BattleEventType.TestEvent, f.Toma, f.Enemy);
            Drain(f);

            Assert.That(Read(f, f.Toma, order, "Trace").Integer, Is.EqualTo(1234));
            Assert.That(Read(f, f.Toma, order, "Outer").Integer, Is.EqualTo(18));
            Assert.That(Read(f, f.Toma, order, "Middle").Integer, Is.EqualTo(30));
            Assert.That(Read(f, f.Toma, order, "Inner").Integer, Is.EqualTo(42));
            Assert.That(Read(f, f.Toma, order, "InnerDefault").Integer, Is.EqualTo(5));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Toma)[0].Memory[1], Is.EqualTo(9));
            Assert.That(f.HP(f.Toma), Is.EqualTo(905));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(985));
        }

        [TestCase(1)]
        [TestCase(3)]
        public void SameTriggerRecursionSpendsOnlyTheAuthoredAllowanceUntilTurnReset(int allowance)
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                Spend + "SelectTarget Self\nPushConst 2\nDealFlatDamage\nEnd", TriggerOwnerType.Target, 0,
                Memory("Charges", MemoryComparison.Greater, 0));
            content.AddTrigger(definition, BattleEventType.TurnStarted, BattleEventPhase.PostResolution,
                "ResetMemory Instance Charges Integer\nEnd", TriggerOwnerType.Target);
            content.Behaviour(definition).Triggers[0].Timing = ReactionTiming.DuringSettlement;
            content.Behaviour(definition).Memory.Add(Integer("Charges", allowance));

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Enemy, definition);
            Damage(f, f.Toma, f.Enemy, 10);
            Drain(f);
            Assert.That(Facts(f, PresentationFactType.DamageApplied), Has.Length.EqualTo(allowance + 1));
            Assert.That(Read(f, f.Enemy, order, "Charges").Integer, Is.Zero);

            Damage(f, f.Mei, f.Enemy, 10);
            Drain(f);
            Assert.That(Facts(f, PresentationFactType.DamageApplied), Has.Length.EqualTo(allowance + 2));

            Signal(f, BattleEventType.TurnStarted, f.Battle, f.Enemy);
            Drain(f);
            Assert.That(Read(f, f.Enemy, order, "Charges").Integer, Is.EqualTo(allowance));
            Damage(f, f.Toma, f.Enemy, 10);
            Drain(f);
            Assert.That(Facts(f, PresentationFactType.DamageApplied), Has.Length.EqualTo(2 * allowance + 3));
        }

        [Test]
        public void TwoRegistrationsCanReactToEachOtherUntilTheirOwnChargesRunOut()
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                Spend + "PushRef Source\nSelectReference\nPushConst 1\nDealFlatDamage\nEnd", TriggerOwnerType.Target, 0,
                Memory("Charges", MemoryComparison.Greater, 0));
            content.Behaviour(definition).Triggers[0].Timing = ReactionTiming.DuringSettlement;
            content.Behaviour(definition).Memory.Add(Integer("Charges", 2));

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int first = Attach(f, f.Toma, definition);
            int second = Attach(f, f.Mei, definition);
            Damage(f, f.Mei, f.Toma, 10);
            Drain(f);

            Assert.That(Read(f, f.Toma, first, "Charges").Integer, Is.Zero);
            Assert.That(Read(f, f.Mei, second, "Charges").Integer, Is.Zero);
            uint toma = f.EM.GetComponentData<CardRuntimeID>(f.Toma).Value;
            uint mei = f.EM.GetComponentData<CardRuntimeID>(f.Mei).Value;
            Assert.That(Facts(f, PresentationFactType.DamageApplied).Select(x => x.FactMetadata.TargetRuntimeID),
                Is.EqualTo(new[] { toma, mei, toma, mei, toma }));
            Assert.That(f.HP(f.Toma), Is.EqualTo(988));
            Assert.That(f.HP(f.Mei), Is.EqualTo(998));
        }

        [Test]
        public void TriggerProvenanceDistinguishesRegistrationsOfTheSameDefinitionOnTheSameOwner()
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 5\nDealFlatDamage\nEnd", TriggerOwnerType.Source, 0,
                Memory("Generate", MemoryComparison.Equal, 1));
            content.AddTrigger(definition, BattleEventType.DamageApplied, BattleEventPhase.PostResolution,
                "PushInt 1\nStoreMemory Instance OwnResult Integer\nEnd", TriggerOwnerType.Source, 0, FromTrigger(0));
            content.AddTrigger(definition, BattleEventType.DamageApplied, BattleEventPhase.PostResolution,
                "PushRef OriginatingBehaviour\nStoreMemory Instance Producer Runtime\n"
                + "PushRef OriginatingTrigger\nStoreMemory Instance ProducerTrigger Integer\nEnd", TriggerOwnerType.Source, 0,
                new EventConditionDefinition { Type = ConditionType.NotFromOwnBehaviour });
            var authored = content.Behaviour(definition);
            authored.Triggers[1].Timing = ReactionTiming.DuringSettlement;
            authored.Triggers[2].Timing = ReactionTiming.DuringSettlement;
            authored.Memory.Add(Integer("Generate"));
            authored.Memory.Add(Integer("OwnResult"));
            authored.Memory.Add(Integer("ProducerTrigger", -1));
            authored.Memory.Add(new GameplayMemoryVariable { Name = "Producer", Type = GameplayValueType.Runtime });

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int first = Attach(f, f.Toma, definition);
            int second = Attach(f, f.Toma, definition);
            Assert.That(BehaviourRegistration.TryFind(f.EM, f.Toma, first, out _, out var registration), Is.True);
            var store = new GameplayMemoryStore(f.EM, f.Battle);
            Assert.That(store.TryWrite(registration.MemoryScope, StableHash32.HashFromString("Generate"),
                GameplayValue.FromInteger(1), 0, false), Is.True);
            Signal(f, BattleEventType.TestEvent, f.Toma, f.Enemy);
            Drain(f);

            uint owner = f.EM.GetComponentData<CardRuntimeID>(f.Toma).Value;
            Assert.That(Read(f, f.Toma, first, "OwnResult").Integer, Is.EqualTo(1));
            Assert.That(Read(f, f.Toma, first, "Producer", GameplayValueType.Runtime).ID, Is.Zero);
            Assert.That(Read(f, f.Toma, second, "OwnResult").Integer, Is.Zero);
            Assert.That(Read(f, f.Toma, second, "Producer", GameplayValueType.Runtime).ID,
                Is.EqualTo(BehaviourRegistration.Identity(owner, first)));
            Assert.That(Read(f, f.Toma, second, "ProducerTrigger").Integer, Is.Zero);
        }

        [Test]
        public void DefensiveSelfDamageFeedsOnlyItsOwnTallyBeforeTheDeferredRetaliation()
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                "PushRef Source\nStoreMemory Instance Attacker Character\nSelectTarget Self\n"
                + "PushEventValue HealthLost\nPushConst 0.1\nMul\nDealFlatDamage\n"
                + "LoadMemory Instance Tally Float\nPushConst 19\nGreater\nJumpIfFalse done\n"
                + "PushBool true\nStoreMemory Instance Ready Boolean\ndone:\nEnd", TriggerOwnerType.Any, 0,
                new EventConditionDefinition { Type = ConditionType.SourceIsEnemy });
            content.AddTrigger(definition, BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                "LoadMemory Instance Tally Float\nPushEventValue HealthLost\nAdd\nStoreMemory Instance Tally Float\nEnd",
                TriggerOwnerType.Target, 0, FromTrigger(0));
            content.AddTrigger(definition, BattleEventType.DamageReceived, BattleEventPhase.PostResolution,
                "LoadMemory Instance Ready Boolean\nJumpIfFalse done\n"
                + "LoadMemory Instance Attacker Character\nSelectReference\nPushConst 7\nDealFlatDamage\n"
                + "ResetMemory Instance Ready Boolean\ndone:\nEnd", TriggerOwnerType.Any, 0,
                new EventConditionDefinition { Type = ConditionType.SourceIsEnemy });
            var authored = content.Behaviour(definition);
            authored.Triggers[0].Timing = ReactionTiming.DuringSettlement;
            authored.Triggers[1].Timing = ReactionTiming.DuringSettlement;
            authored.Triggers[2].Timing = ReactionTiming.AfterExecution;
            authored.Memory.Add(new GameplayMemoryVariable { Name = "Tally", Type = GameplayValueType.Float });
            authored.Memory.Add(new GameplayMemoryVariable { Name = "Attacker", Type = GameplayValueType.Character });
            authored.Memory.Add(new GameplayMemoryVariable { Name = "Ready", Type = GameplayValueType.Boolean });

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Toma, definition);
            Damage(f, f.Toma, f.Toma, 9);
            Drain(f);
            Assert.That(Read(f, f.Toma, order, "Tally", GameplayValueType.Float).Float, Is.Zero);

            var enemyStats = f.EM.GetComponentData<CharacterRuntimeStatBaseline>(f.Enemy);
            enemyStats.Attack = 100;
            enemyStats.CritRATE = 100;
            enemyStats.CritDMG = 100;
            f.EM.SetComponentData(f.Enemy, enemyStats);
            Emit(f, new BattleEvent
            {
                Type = BattleEventType.DamageRequested,
                Scope = BattleEventScope.Global,
                Source = f.Enemy,
                Target = f.Mei,
                Payload = new EventPayload { Damage = new DamagePayload { AttackMultiplier = 1 } },
            });
            Drain(f);

            var hits = Facts(f, PresentationFactType.DamageApplied);
            Assert.That(hits[1].FactPayload.HitPayload.IsCrit, Is.True);
            Assert.That(hits.Select(x => x.FactPayload.HitPayload.Damage), Is.EqualTo(new[] { 9f, 200f, 20f, 7f }));
            Assert.That(Read(f, f.Toma, order, "Tally", GameplayValueType.Float).Float, Is.EqualTo(20));
            Assert.That(f.HP(f.Toma), Is.EqualTo(971));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(993));
        }

        [TestCase(ReactionTiming.DuringSettlement, 1)]
        [TestCase(ReactionTiming.AfterExecution, 0)]
        public void ReactionTimingStillControlsVisibilityAtResumeAndActionCompletion(
            ReactionTiming timing, int expectedBeforeCompletion)
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("PushConst 1000\nDealFlatDamage\nEnd");
            int definition = content.Add(BattleEventType.ActionPerformed, BattleEventPhase.PreResolution,
                "SelectTarget Self\nPushConst 5\nHeal Flat\nLoadMemory Instance Count Integer\n"
                + "StoreMemory Instance AtResume Integer\nEnd", TriggerOwnerType.Source);
            content.AddTrigger(definition, BattleEventType.HealingApplied, BattleEventPhase.PostResolution,
                "PushInt 1\nStoreMemory Instance Count Integer\nEnd", TriggerOwnerType.Source, 0, FromTrigger(0));
            content.AddTrigger(definition, BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "LoadMemory Instance Count Integer\nStoreMemory Instance AtCompletion Integer\nEnd", TriggerOwnerType.Source);
            var authored = content.Behaviour(definition);
            authored.Triggers[1].Timing = timing;
            foreach (string name in new[] { "Count", "AtResume", "AtCompletion" })
                authored.Memory.Add(Integer(name));

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Toma, definition);
            BindAttack(f, attack, f.Toma);
            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();

            Assert.That(ActionQueueService.IsSettled(f.EM, f.Battle), Is.True);
            Assert.That(Read(f, f.Toma, order, "AtResume").Integer, Is.EqualTo(expectedBeforeCompletion));
            Assert.That(Read(f, f.Toma, order, "AtCompletion").Integer, Is.EqualTo(expectedBeforeCompletion));
            Assert.That(Read(f, f.Toma, order, "Count").Integer, Is.EqualTo(1));
            Assert.That(Facts(f, PresentationFactType.EntityKilled), Has.Length.EqualTo(1));
            Assert.That(Facts(f, PresentationFactType.ActionCompleted), Has.Length.EqualTo(1));
        }

        [Test]
        public void CommittedDeathReleasesBothSuspendedInvocationsAndAllowsANewDeathReaction()
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PreResolution,
                AppendTrace(1) + "PushConst 10\nDealFlatDamage\n" + AppendTrace(7) + "End", TriggerOwnerType.Source);
            content.AddTrigger(definition, BattleEventType.DamageApplied, BattleEventPhase.PostResolution,
                AppendTrace(2) + "SelectTarget Self\nPushConst 5\nHeal Flat\n" + AppendTrace(8) + "End",
                TriggerOwnerType.Source, 0, FromTrigger(0));
            content.AddTrigger(definition, BattleEventType.HealingApplied, BattleEventPhase.PostResolution,
                AppendTrace(9) + "End", TriggerOwnerType.Source, 0, FromTrigger(1));
            content.AddTrigger(definition, BattleEventType.EntityKilled, BattleEventPhase.PostResolution,
                AppendTrace(3) + "End", TriggerOwnerType.Target);
            var authored = content.Behaviour(definition);
            authored.Triggers[1].Timing = ReactionTiming.DuringSettlement;
            authored.Triggers[2].Timing = ReactionTiming.DuringSettlement;
            authored.Triggers[3].OwnerLifecycle = OwnerLifecycleRequirement.OwnCommittedDeath;
            authored.Memory.Add(Integer("Trace"));

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Toma, definition);
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = 750 });
            Signal(f, BattleEventType.TestEvent, f.Toma, f.Enemy);
            // The generation-one root can settle while the healing result waits on its
            // generation-two reaction. Both gameplay invocations are suspended then.
            Emit(f, new BattleEvent
            {
                Type = BattleEventType.DamageRequested, Scope = BattleEventScope.Targeted,
                Source = f.Enemy, Target = f.Toma, StructuralData = new EventStructuralData { Generation = 1 },
                Payload = new EventPayload { Damage = new DamagePayload { BaseDamage = 1000, IsFlat = true } },
            });
            Emit(f, new BattleEvent
            {
                Type = BattleEventType.DamageRequested, Scope = BattleEventScope.Targeted,
                Source = f.Mei, Target = f.Enemy, StructuralData = new EventStructuralData { Generation = 3 },
                Payload = new EventPayload { Damage = new DamagePayload { BaseDamage = 7, IsFlat = true } },
            });
            Drain(f);

            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Toma), Is.True);
            Assert.That(Read(f, f.Toma, order, "Trace").Integer, Is.EqualTo(123));
            Assert.That(Facts(f, PresentationFactType.HealingApplied), Has.Length.EqualTo(1));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(983));
        }

        [Test]
        public void InterruptingTheNestedOperationSettlesItsOutcomeBeforeEitherVmTailResumes()
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 13\nDealFlatDamage\n" + AppendTrace(5) + "End", TriggerOwnerType.Source);
            content.AddTrigger(definition, BattleEventType.DamageApplied, BattleEventPhase.PostResolution,
                AppendTrace(1) + "SelectTarget Self\nPushConst 200\nDealFlatDamage\nPushOperationSucceeded\nJumpIfTrue done\n"
                + AppendTrace(4) + "done:\nEnd", TriggerOwnerType.Source, 0, FromTrigger(0));
            content.AddTrigger(definition, BattleEventType.InterruptionOccurred, BattleEventPhase.PostResolution,
                AppendTrace(2) + "PushConst 5\nHeal Flat\n" + AppendTrace(3) + "End",
                TriggerOwnerType.Target, 0, new EventConditionDefinition
                {
                    Type = ConditionType.InterruptedEventTypeEquals, ReferenceID = (uint)BattleEventType.DamageRequested,
                }, FromTrigger(1));
            var authored = content.Behaviour(definition);
            authored.Triggers[1].Timing = ReactionTiming.DuringSettlement;
            authored.Memory.Add(Integer("Trace"));
            int interceptor = content.Add(BattleEventType.DamageRequested, BattleEventPhase.Interception,
                "TryInterrupt\nEnd", TriggerOwnerType.Target, 0,
                new EventConditionDefinition { Type = ConditionType.FromBehaviourDefinition, OriginBehaviourID = authored.ID });

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Toma, definition);
            Attach(f, f.Toma, interceptor);
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = 900 });
            Signal(f, BattleEventType.TestEvent, f.Toma, f.Enemy);
            Drain(f);

            Assert.That(Read(f, f.Toma, order, "Trace").Integer, Is.EqualTo(12345));
            Assert.That(Facts(f, PresentationFactType.DamageApplied), Has.Length.EqualTo(1));
            Assert.That(Facts(f, PresentationFactType.HealingApplied), Has.Length.EqualTo(1));
            Assert.That(f.HP(f.Toma), Is.EqualTo(905));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(987));
        }

        [Test]
        public void NonterminatingNestedHealingHitsTheEventLimitWithoutCompletingTheAction()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("SelectTarget Self\nPushConst 1\nHeal Flat\nEnd");
            int recursion = content.Add(BattleEventType.HealingApplied, BattleEventPhase.PostResolution,
                "PushConst 1\nHeal Flat\nEnd", TriggerOwnerType.Target);
            content.Behaviour(recursion).Triggers[0].Timing = ReactionTiming.DuringSettlement;

            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            BindAttack(f, attack, f.Toma);
            Attach(f, f.Toma, recursion);
            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();

            Assert.That(f.EM.GetComponentData<ActionSchedulerState>(f.Battle).Failure, Is.EqualTo(SchedulerFailure.EventExecutionLimit));
            Assert.That(Facts(f, PresentationFactType.HealingApplied).Length, Is.GreaterThan(2));
            Assert.That(Facts(f, PresentationFactType.ActionCompleted), Is.Empty);
            Assert.That(f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle).Length, Is.Zero);
        }
    }
}
