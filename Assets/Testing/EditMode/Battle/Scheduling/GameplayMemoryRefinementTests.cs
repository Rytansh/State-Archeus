using System;
using System.Diagnostics;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Data.Effects;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Snapshots;
using Archeus.Battle.Systems.Effects;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using static Archeus.Testing.Battle.Scheduling.SimulationLifecycleTests;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class GameplayMemoryRefinementTests
    {
        private static uint Name(string name) => StableHash32.HashFromString(name);
        private static GameplayMemoryStore Store(SchedulerTestFixture f) => new(f.EM, f.Battle);

        private static void Signal(SchedulerTestFixture f, Entity source, Entity target) =>
            Emit(f, new BattleEvent { Type = BattleEventType.TestEvent, Source = source, Target = target, Scope = BattleEventScope.Targeted });

        private static float Tally(GameplayMemoryStore memory, ulong scope)
        {
            Assert.That(memory.TryRead(scope, Name("Tally"), GameplayValueType.Float, 0, false, out var value, out _), Is.True);
            return value.Float;
        }

        [Test]
        public void ProviderOriginTagsCannotGrantAccessAndOnlyTheExpiredInstanceRetires()
        {
            using var content = new InterceptionTestContent();
            int apply = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 1\nPushConst 2\nApplyEffect Attention\nPushConst 3\nPushConst 4\nApplyEffect Attention\nEnd",
                TriggerOwnerType.Source);
            int granted = content.Add(BattleEventType.EffectApplied, BattleEventPhase.PostResolution,
                "PushConst 5\nStoreMemory Effect Tally Float\nEnd", TriggerOwnerType.Target, 0,
                new EventConditionDefinition { Type = ConditionType.FromOwnOrigin });
            int terminal = content.Add(BattleEventType.EffectExpired, BattleEventPhase.PostResolution,
                "SelectTarget Self\nLoadMemory Origin Tally Float\nDealFlatDamage\nEnd", TriggerOwnerType.Target, 0,
                new EventConditionDefinition { Type = ConditionType.FromOwnOrigin });
            content.Behaviour(granted).Triggers.Add(content.Behaviour(terminal).Triggers[0]);
            content.EffectMemory.Add(new GameplayMemoryVariable { Name = "Tally", Type = GameplayValueType.Float });
            content.EffectBehaviour = granted;

            var privateRead = new EventConditionDefinition
            {
                Type = ConditionType.MemoryCompare, MemoryBinding = "Origin", MemoryVariable = "Tally",
                MemoryType = GameplayValueType.Float, MemoryComparison = MemoryComparison.GreaterEqual,
                MemoryOperand = new GameplayMemoryVariable { Type = GameplayValueType.Float },
            };
            int observer = content.Add(BattleEventType.EffectApplied, BattleEventPhase.PostResolution,
                "PushConst 1\nStoreState 0\nEnd", TriggerOwnerType.Target, 0, privateRead);
            content.Behaviour(observer).Triggers.Add(new BehaviourTriggerDefinition
            {
                EventType = BattleEventType.EffectExpired, Phase = BattleEventPhase.PostResolution,
                OwnerType = TriggerOwnerType.Target, VMProgramID = content.Behaviour(observer).Triggers[0].VMProgramID,
                Conditions = new() { privateRead },
            });
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, apply);
            Attach(f, f.Enemy, observer, new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = 1 });
            f.EM.SetComponentData(f.Enemy, new CurrentHealth { Value = 30 });
            Signal(f, f.Mei, f.Enemy);
            Drain(f);

            var effects = f.EM.GetBuffer<ActiveEffect>(f.Enemy);
            Assert.That(effects.Length, Is.EqualTo(2));
            var first = effects[0].Provider;
            var second = effects[1].Provider;
            Assert.That(first.ID, Is.EqualTo(1));
            Assert.That(second.ID, Is.Not.EqualTo(first.ID));
            Assert.That(first.Kind, Is.EqualTo(GameplayMemoryScopeKind.Effect));
            var memory = Store(f);
            Assert.That(Tally(memory, first.ID), Is.EqualTo(5));
            Assert.That(Tally(memory, second.ID), Is.EqualTo(5));
            Assert.That(memory.TryWrite(first.ID, Name("Tally"), GameplayValue.FromFloat(30), 0, false), Is.True);
            Assert.That(Tally(memory, second.ID), Is.EqualTo(5));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Enemy)[0].Memory.Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<GameplayMemorySlot>(f.Battle).Length, Is.Zero, "Baked schemas are shared.");

            var snapshot = BattleStateSnapshot.Capture(f.EM, f.Battle);
            var duration = f.World.CreateSystem<EffectDurationProcessingSystem>();
            void Expire()
            {
                f.EM.AddComponent<EffectDurationsProcessingTag>(f.Battle);
                duration.Update(f.World.Unmanaged);
                Drain(f);
            }
            Expire();
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.True);
            var death = f.EM.GetComponentData<Dead>(f.Enemy).LastDeath;
            Assert.That(death.ResponsibleProvider, Is.EqualTo(first));
            Assert.That(Store(f).TryGetScope(first.ID, out _), Is.False);
            Assert.That(Tally(Store(f), second.ID), Is.EqualTo(5));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Enemy)[0].Memory.Length, Is.Zero);

            snapshot.Restore(f.EM);
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.False);
            Assert.That(Tally(Store(f), first.ID), Is.EqualTo(30));
            Expire();
            Assert.That(f.EM.GetComponentData<Dead>(f.Enemy).LastDeath.DeathOrdinal, Is.EqualTo(death.DeathOrdinal));
            Assert.That(f.EM.GetComponentData<Dead>(f.Enemy).LastDeath.ResponsibleProvider, Is.EqualTo(first));
        }

        [Test]
        public void EffectRefreshKeepsIdentityAndMemory()
        {
            using var content = new InterceptionTestContent();
            content.EffectStacking = StackingBehaviour.RefreshDuration;
            content.EffectMemory.Add(new GameplayMemoryVariable { Name = "Tally", Type = GameplayValueType.Float });
            int apply = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 4\nPushConst 10\nApplyEffect Attention\nEnd", TriggerOwnerType.Source);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, apply);
            Signal(f, f.Mei, f.Enemy);
            Drain(f);
            ulong id = f.EM.GetBuffer<ActiveEffect>(f.Enemy)[0].InstanceID;
            Assert.That(Store(f).TryWrite(id, Name("Tally"), GameplayValue.FromFloat(12), 0, false), Is.True);

            Signal(f, f.Mei, f.Enemy);
            Drain(f);
            var effect = f.EM.GetBuffer<ActiveEffect>(f.Enemy);
            Assert.That(effect.Length, Is.EqualTo(1));
            Assert.That(effect[0].InstanceID, Is.EqualTo(id));
            Assert.That(Tally(Store(f), id), Is.EqualTo(12));
        }

        [Test]
        public void BindingPermissionsAndScopeDisposalSurviveSnapshotAndRevival()
        {
            using var content = new InterceptionTestContent();
            int read = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "LoadMemory Ledger Tally Float\nStoreState 0\nEnd", TriggerOwnerType.Source);
            int write = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 90\nStoreMemory Ledger Tally Float\nEnd", TriggerOwnerType.Source);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, read);
            Attach(f, f.Toma, write);
            Damage(f, f.Toma, f.Enemy, 1000);
            Drain(f);
            Health(f, BattleEventType.RevivalRequested, f.Mei, f.Enemy, 25);
            Drain(f);
            var memory = Store(f);
            var schema = new[] { new GameplayMemoryDeclaration { NameID = Name("Tally"), Default = GameplayValue.FromFloat(7) } };
            ulong scope = memory.Create(GameplayMemoryScopeKind.Context, 100, 91, schema);
            uint alias = GameplayMemoryOperands.Binding("Ledger");
            Assert.That(memory.Bind(f.Mei, alias, scope, access: GameplayMemoryAccess.ReadOnly,
                expectedKind: GameplayMemoryScopeKind.Effect), Is.False);
            Assert.That(memory.Bind(f.Mei, alias, scope, access: GameplayMemoryAccess.ReadOnly), Is.True);
            Assert.That(memory.Bind(f.Toma, alias, scope, access: GameplayMemoryAccess.ReadOnly), Is.True);

            var snapshot = BattleStateSnapshot.Capture(f.EM, f.Battle);
            Assert.That(memory.DisposeScope(scope), Is.True);
            ulong replacement = memory.Create(GameplayMemoryScopeKind.Context, 100, 91, schema);
            Assert.That(replacement, Is.GreaterThan(scope));
            Assert.That(memory.ResolveBinding(100, -1, alias), Is.Zero);
            snapshot.Restore(f.EM);

            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.False);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(25));
            Assert.That(CharacterLifecycle.DeathOrdinal(f.EM, f.Enemy), Is.EqualTo(1));
            Assert.That(Store(f).ResolveBinding(100, -1, alias), Is.EqualTo(scope));
            Signal(f, f.Mei, f.Enemy);
            Drain(f);
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Mei)[0].Memory[0], Is.EqualTo(7));

            Signal(f, f.Toma, f.Enemy);
            f.Events.Update(f.World.Unmanaged);
            Assert.That(ActionQueueService.Healthy(f.EM, f.Battle), Is.False);
            Assert.That(Tally(Store(f), scope), Is.EqualTo(7));
        }

        [Test]
        public void ProviderHandleFromAnotherBattleCannotAuthorizeAGrantWithTheSameNumericID()
        {
            using var world = new World("Provider identity domains");
            using var a = new SchedulerTestFixture(false, sharedWorld: world, battleID: 99);
            using var b = new SchedulerTestFixture(false, sharedWorld: world, battleID: 100);
            var aa = Store(a);
            var bb = Store(b);
            ulong first = aa.Create(GameplayMemoryScopeKind.Effect, 100, 5, ReadOnlySpan<GameplayMemoryDeclaration>.Empty);
            ulong second = bb.Create(GameplayMemoryScopeKind.Effect, 100, 5, ReadOnlySpan<GameplayMemoryDeclaration>.Empty);
            Assert.That(first, Is.EqualTo(second));
            Assert.That(aa.TryGetProvider(first, GameplayMemoryScopeKind.Effect, out var provider), Is.True);
            Assert.That(bb.TryGetProvider(second, GameplayMemoryScopeKind.Effect, out var local), Is.True);
            Assert.That(provider, Is.Not.EqualTo(local));
            Assert.That(() => BehaviourRegistration.RegisterProvided(b.EM, b.Battle, b.Mei, 0, provider),
                Throws.TypeOf<ArgumentException>());
        }

        [Test]
        public void FieldCapacityFailureDoesNotPartiallyWriteAStructuredRecord()
        {
            using var f = new SchedulerTestFixture(false);
            var memory = Store(f);
            uint value = Name("Value");
            uint ready = Name("Ready");
            ulong scope = memory.Create(GameplayMemoryScopeKind.Context, 100, 8, new[]
            {
                new GameplayMemoryDeclaration { NameID = value, Default = GameplayValue.FromFloat(0), KeyCapacity = 3 },
                new GameplayMemoryDeclaration { NameID = ready, Default = GameplayValue.FromBoolean(false), KeyCapacity = 1 },
            });
            Assert.That(memory.TryWrite(scope, ready, GameplayValue.FromBoolean(true), 201, true), Is.True);
            Assert.That(memory.TryWriteRecord(scope, 202, new[]
            {
                new GameplayMemoryFieldValue { NameID = value, Value = GameplayValue.FromFloat(12) },
                new GameplayMemoryFieldValue { NameID = ready, Value = GameplayValue.FromBoolean(true) },
            }), Is.False);
            Assert.That(memory.TryRead(scope, value, GameplayValueType.Float, 202, true, out _, out bool exists), Is.True);
            Assert.That(exists, Is.False);
        }

        [Test]
        public void VmCanTraverseTheWholeKeyCapacityInOneInvocation()
        {
            using var content = new InterceptionTestContent();
            const string loop = "loop:\nLoadMemory Local Cursor Character\nNextKey Instance Record Float\n"
                + "StoreMemory Local Cursor Character\nLoadMemory Local Cursor Character\n"
                + "LoadMemory Local Sentinel Character\nEqual\nJumpIfTrue done\n"
                + "LoadMemory Instance Seen Integer\nPushInt 1\nAdd\nStoreMemory Instance Seen Integer\n"
                + "Jump loop\ndone:\nEnd";
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution, loop, TriggerOwnerType.Source);
            var authored = content.Behaviour(definition);
            authored.Memory.Add(new GameplayMemoryVariable
            {
                Name = "Record", Type = GameplayValueType.Float, KeyCapacity = GameplayMemoryStore.MaximumKeys,
            });
            authored.Memory.Add(new GameplayMemoryVariable { Name = "Seen", Type = GameplayValueType.Integer });
            var program = content.ProgramDefinition(content.ProgramCount - 1);
            program.InvocationMemory.Add(new GameplayMemoryVariable { Name = "Cursor", Type = GameplayValueType.Character });
            program.InvocationMemory.Add(new GameplayMemoryVariable { Name = "Sentinel", Type = GameplayValueType.Character });
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Mei, definition);
            Assert.That(BehaviourRegistration.TryFind(f.EM, f.Mei, order, out _, out var instance), Is.True);
            var memory = Store(f);
            for (uint i = 1; i <= GameplayMemoryStore.MaximumKeys; i++)
                Assert.That(memory.TryWrite(instance.MemoryScope, Name("Record"), GameplayValue.FromFloat(i), i, true), Is.True);
            Signal(f, f.Mei, f.Enemy);
            Drain(f);
            Assert.That(memory.TryRead(instance.MemoryScope, Name("Seen"), GameplayValueType.Integer,
                0, false, out var count, out _), Is.True);
            Assert.That(count.Integer, Is.EqualTo(GameplayMemoryStore.MaximumKeys));
        }

        [TestCase(10)]
        [TestCase(100)]
        [TestCase(1000)]
        public void ScaledUnrelatedMemoryPreservesLookupsIterationAndCleanup(int scopes)
        {
            using var f = new SchedulerTestFixture(false);
            uint keyField = Name("Keyed");
            var declaration = new[]
            {
                new GameplayMemoryDeclaration { NameID = keyField, Default = GameplayValue.FromInteger(0), KeyCapacity = 10 },
            };
            var memory = Store(f);
            var ids = new ulong[scopes];
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < scopes; i++)
            {
                ids[i] = memory.Create(GameplayMemoryScopeKind.Context, 100, (ulong)i, declaration);
                for (uint key = 10; key > 0; key--)
                    Assert.That(memory.TryWrite(ids[i], keyField, GameplayValue.FromInteger(key + i), key, true), Is.True);
            }
            ulong middle = ids[scopes / 2];
            uint cursor = 0;
            for (uint key = 1; key <= 10; key++)
            {
                Assert.That(memory.TryNextKey(middle, keyField, GameplayValueType.Integer, cursor, out cursor), Is.True);
                Assert.That(cursor, Is.EqualTo(key));
            }
            for (int i = 0; i < 500; i++)
                Assert.That(memory.TryWrite(middle, keyField, GameplayValue.FromInteger(i), 6, true), Is.True);
            Assert.That(memory.TryRead(middle, keyField, GameplayValueType.Integer, 6, true, out var value, out bool exists), Is.True);
            Assert.That(exists && value.Integer == 499, Is.True);
            for (int i = scopes - 1; i >= 0; i--)
                Assert.That(memory.DisposeScope(ids[i]), Is.True);
            Assert.That(f.EM.GetBuffer<GameplayMemoryEntry>(f.Battle).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<GameplayMemorySlot>(f.Battle).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<GameplayMemoryScope>(f.Battle).Length, Is.Zero);
            TestContext.WriteLine($"{scopes} scopes, {scopes * 10} keys, {timer.Elapsed.TotalMilliseconds:F2} ms including assertions; "
                + $"operand stack {UnsafeUtility.SizeOf<GameplayOperandStack>()} bytes.");
        }
    }
}
