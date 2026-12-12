using System;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Events.Resolvers;
using Archeus.Battle.Snapshots;
using Archeus.Battle.Systems.Effects;
using Archeus.Battle.VM.Execution;
using Archeus.Content.Registries;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using static Archeus.Testing.Battle.Scheduling.SimulationLifecycleTests;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class GameplayMemoryIntegrationTests
    {
        private const string Increment = "LoadMemory Instance Uses Integer\nPushInt 1\nAdd\nStoreMemory Instance Uses Integer\nEnd";
        private static uint Name(string name) => StableHash32.HashFromString(name);
        private static GameplayMemoryVariable Integer(string name, int value = 0, ushort capacity = 0) =>
            new GameplayMemoryVariable
            {
                Name = name, Type = GameplayValueType.Integer, IntegerDefault = value, KeyCapacity = capacity,
            };

        private static GameplayMemoryVariable Float(string name, float value = 0, ushort capacity = 0) =>
            new GameplayMemoryVariable
            {
                Name = name, Type = GameplayValueType.Float, FloatDefault = value, KeyCapacity = capacity,
            };

        private static GameplayMemoryStore Store(SchedulerTestFixture f) => new(f.EM, f.Battle);
        private static ulong Instance(SchedulerTestFixture f, Entity owner, int order)
        {
            Assert.That(BehaviourRegistration.TryFind(f.EM, owner, order, out _, out var instance), Is.True);
            return instance.MemoryScope;
        }

        private static GameplayValue Read(SchedulerTestFixture f, ulong scope, string name, GameplayValueType type,
            uint key = 0, bool? expectedRecord = null)
        {
            Assert.That(Store(f).TryRead(scope, Name(name), type, key, key != 0, out var value, out bool exists), Is.True);
            if (expectedRecord.HasValue)
                Assert.That(exists, Is.EqualTo(expectedRecord.Value));
            return value;
        }

        private static void Signal(SchedulerTestFixture f, BattleEventType type, Entity owner, Entity target,
            bool global = false, FlowPayload flow = default)
        {
            Emit(f, new BattleEvent
            {
                Type = type,
                Scope = global ? BattleEventScope.Global : BattleEventScope.Targeted,
                Source = owner,
                Target = target,
                Payload = new EventPayload { Flow = flow },
            });
        }

        [Test]
        public void LiveCountersRevalidateAndEachRegistrationKeepsItsOwnDefaultsAndLifetime()
        {
            using var content = new InterceptionTestContent();
            var guard = new EventConditionDefinition
            {
                Type = ConditionType.MemoryCompare, MemoryVariable = "Uses", MemoryType = GameplayValueType.Integer,
                MemoryComparison = MemoryComparison.Less, MemoryOperand = Integer("limit", 6),
            };
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                Increment, TriggerOwnerType.Source, 0, guard);
            var authored = content.Behaviour(definition);
            authored.Memory.Add(Integer("Uses", 5));
            authored.Triggers.Add(authored.Triggers[0]); // Both requests initially qualify for the last charge.
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int first = Attach(f, f.Mei, definition, new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = 101 });
            int second = Attach(f, f.Mei, definition, new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = 102 });
            int other = Attach(f, f.Toma, definition);
            ulong firstScope = Instance(f, f.Mei, first);
            ulong secondScope = Instance(f, f.Mei, second);
            ulong otherScope = Instance(f, f.Toma, other);
            Assert.That(BehaviourRegistration.SetEnabled(f.EM, f.Mei, second, false), Is.True);

            Signal(f, BattleEventType.TestEvent, f.Mei, f.Enemy);
            Drain(f);
            Assert.That(Read(f, firstScope, "Uses", GameplayValueType.Integer).Integer, Is.EqualTo(6));
            Assert.That(Read(f, secondScope, "Uses", GameplayValueType.Integer).Integer, Is.EqualTo(5));
            Assert.That(Read(f, otherScope, "Uses", GameplayValueType.Integer).Integer, Is.EqualTo(5));

            Assert.That(BehaviourRegistration.Unregister(f.EM, f.Battle, f.Mei, first), Is.True);
            Assert.That(Store(f).TryGetScope(firstScope, out _), Is.False);
            Assert.That(BehaviourRegistration.SetEnabled(f.EM, f.Mei, second, true), Is.True);
            int replacement = Attach(f, f.Mei, definition);
            Assert.That(replacement, Is.GreaterThan(second));
            Assert.That(BehaviourRegistration.TryFind(f.EM, f.Mei, second, out int offset, out var grant), Is.True);
            Assert.That(offset, Is.Zero);
            Assert.That(grant.Origin.InstanceID, Is.EqualTo(102));
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Enemy);
            Drain(f);
            Assert.That(Read(f, secondScope, "Uses", GameplayValueType.Integer).Integer, Is.EqualTo(6));
            Assert.That(Read(f, Instance(f, f.Mei, replacement), "Uses", GameplayValueType.Integer).Integer, Is.EqualTo(6));
        }

        [Test]
        public void KeyedCountersUseStableIDsAndEnforceCapacityWithoutCreatingEntriesOnRead()
        {
            using var content = new InterceptionTestContent();
            const string counter = "PushRef Target\nPushRef Target\nLoadKeyed Instance Uses Integer\nPushInt 1\nAdd\nStoreKeyed Instance Uses Integer\nEnd";
            var guard = new EventConditionDefinition
            {
                Type = ConditionType.MemoryKeyCompare, Target = ConditionTarget.Target,
                MemoryVariable = "Uses", MemoryType = GameplayValueType.Integer,
                MemoryComparison = MemoryComparison.Less, MemoryOperand = Integer("limit", 2),
            };
            int behaviour = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                counter, TriggerOwnerType.Source, 0, guard);
            content.Behaviour(behaviour).Memory.Add(Integer("Uses", capacity: 2));
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int slot = Attach(f, f.Mei, behaviour);
            ulong scope = Instance(f, f.Mei, slot);
            uint mei = f.EM.GetComponentData<CardRuntimeID>(f.Mei).Value;
            uint toma = f.EM.GetComponentData<CardRuntimeID>(f.Toma).Value;
            Assert.That(Read(f, scope, "Uses", GameplayValueType.Integer, mei, false).Integer, Is.Zero);

            for (int i = 0; i < 3; i++)
                Signal(f, BattleEventType.TestEvent, f.Mei, f.Toma);
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Mei);
            Drain(f);
            Assert.That(Read(f, scope, "Uses", GameplayValueType.Integer, toma, true).Integer, Is.EqualTo(2));
            Assert.That(Read(f, scope, "Uses", GameplayValueType.Integer, mei, true).Integer, Is.EqualTo(1));
            var memory = Store(f);
            Assert.That(memory.TryNextKey(scope, Name("Uses"), GameplayValueType.Integer, 0, out uint key), Is.True);
            Assert.That(key, Is.EqualTo(mei));
            Assert.That(memory.TryNextKey(scope, Name("Uses"), GameplayValueType.Integer, key, out key), Is.True);
            Assert.That(key, Is.EqualTo(toma));
            Assert.That(memory.TryWrite(scope, Name("Uses"), GameplayValue.FromInteger(1), 444, true), Is.False);
            Assert.That(memory.TryWrite(scope, Name("Uses"), GameplayValue.FromFloat(1), mei, true), Is.False);
            Assert.That(memory.Reset(scope, Name("Uses"), GameplayValueType.Integer, mei, true), Is.True);
            Assert.That(memory.TryWrite(scope, Name("Uses"), GameplayValue.FromInteger(3), 444, true), Is.True);
            Assert.That(Read(f, scope, "Uses", GameplayValueType.Integer, toma).Integer, Is.EqualTo(2));
        }

        [Test]
        public void ARelatedActorAndAnAttackCanShareADeclaredTallyAndLocalsSurviveYield()
        {
            using var content = new InterceptionTestContent();
            int counter = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "LoadMemory Link Tally Integer\nPushInt 1\nAdd\nStoreMemory Link Tally Integer\nEnd", TriggerOwnerType.Source);
            int attack = content.Program("LoadMemory Link Tally Integer\nStoreMemory Local Saved Integer\n"
                + "PushConst 11\nDealFlatDamage\nPushOperationSucceeded\nJumpIfFalse end\n"
                + "LoadMemory Local Saved Integer\nPushInt 2\nAdd\nStoreMemory Link Tally Integer\nend:\nEnd");
            content.ProgramDefinition(attack).InvocationMemory.Add(Integer("Saved", 100));
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Mei, counter);
            Attach(f, f.Harun, counter);
            BindAttack(f, attack, f.Toma);
            var memory = Store(f);
            ulong scope = memory.Create(GameplayMemoryScopeKind.Character, 101, 101,
                new[] { new GameplayMemoryDeclaration { NameID = Name("Tally"), Default = GameplayValue.FromInteger(13) } });
            ulong unrelated = memory.Create(GameplayMemoryScopeKind.Context, 102, 3,
                new[] { new GameplayMemoryDeclaration { NameID = Name("Tally"), Default = GameplayValue.FromInteger(1) } });
            uint alias = GameplayMemoryOperands.Binding("Link");
            Assert.That(memory.Bind(f.Mei, alias, scope), Is.True);
            Assert.That(memory.Bind(f.Harun, alias, scope), Is.True);
            Assert.That(memory.Bind(f.Toma, alias, scope), Is.True);
            Assert.That(memory.Bind(Entity.Null, alias, scope), Is.False);
            Assert.That(memory.Bind(f.Toma, alias, ulong.MaxValue), Is.False);
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Enemy);
            Signal(f, BattleEventType.TestEvent, f.Harun, f.Enemy);
            Drain(f);
            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();

            Assert.That(Read(f, scope, "Tally", GameplayValueType.Integer).Integer, Is.EqualTo(17));
            Assert.That(Read(f, unrelated, "Tally", GameplayValueType.Integer).Integer, Is.EqualTo(1));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(989));
        }

        [Test]
        public void ActionMemoryLivesThroughCompletionHooksAndIsThenDisposed()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("PushInt 12\nStoreMemory Action Bonus Integer\nPushConst 5\nDealFlatDamage\nEnd");
            content.ProgramDefinition(attack).ActionMemory.Add(Integer("Bonus"));
            int observe = content.Add(BattleEventType.ActionCompleted, BattleEventPhase.PostResolution,
                "LoadMemory Action Bonus Integer\nStoreMemory Instance Observed Integer\nEnd", TriggerOwnerType.Source);
            content.Behaviour(observe).Memory.Add(Integer("Observed"));
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Toma, observe);
            BindAttack(f, attack, f.Toma);
            f.Plan(f.Toma, f.Enemy, definitionID: 82511);
            f.Commit();
            f.RunAction();
            Assert.That(Read(f, Instance(f, f.Toma, order), "Observed", GameplayValueType.Integer).Integer, Is.EqualTo(12));
            foreach (var scope in f.EM.GetBuffer<GameplayMemoryScope>(f.Battle))
                Assert.That(scope.Kind, Is.Not.EqualTo(GameplayMemoryScopeKind.Action));
        }

        [Test]
        public void DeferredPerAllyRecordsAndDisabledInstancesSurviveSnapshotAndConsumeIndependently()
        {
            using var content = new InterceptionTestContent();
            int storeProgram = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushRef Target\nPushRef Target\nLoadKeyed Instance Pending Float\nPushConst 15\nAdd\nStoreKeyed Instance Pending Float\n"
                + "PushRef Target\nPushRef Turn\nStoreKeyed Instance QueuedTurn Turn\nEnd", TriggerOwnerType.Source);
            int restoreProgram = content.Add(BattleEventType.TurnStarted, BattleEventPhase.PostResolution,
                "PushRef Target\nLoadKeyed Instance QueuedTurn Turn\nPushRef Turn\nLess\nJumpIfFalse end\n"
                + "PushRef Target\nLoadKeyed Instance Pending Float\nHeal Flat\nPushRef Target\nRemoveKey Instance Pending Float\n"
                + "PushRef Target\nRemoveKey Instance QueuedTurn Turn\nend:\nEnd", TriggerOwnerType.Any, 0,
                new EventConditionDefinition { Type = ConditionType.ActiveTurnIsAlly },
                new EventConditionDefinition
                {
                    Type = ConditionType.MemoryHasKey, Target = ConditionTarget.Target,
                    MemoryVariable = "Pending", MemoryType = GameplayValueType.Float,
                });
            var authored = content.Behaviour(storeProgram);
            authored.Memory.Add(Float("Pending", capacity: 8));
            authored.Memory.Add(new GameplayMemoryVariable { Name = "QueuedTurn", Type = GameplayValueType.Turn, KeyCapacity = 8 });
            authored.Triggers.Add(content.Behaviour(restoreProgram).Triggers[0]);
            // The helper definition is baked independently as well.
            content.Behaviour(restoreProgram).Memory.AddRange(authored.Memory);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int order = Attach(f, f.Mei, storeProgram);
            int disabled = Attach(f, f.Harun, storeProgram);
            BehaviourRegistration.SetEnabled(f.EM, f.Harun, disabled, false);
            f.EM.SetComponentData(f.Toma, new CurrentHealth { Value = 700 });
            f.EM.SetComponentData(f.Harun, new CurrentHealth { Value = 800 });
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Toma);
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Toma);
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Harun);
            Damage(f, f.Enemy, f.Karathos, 1000);
            Drain(f);
            var snapshot = BattleStateSnapshot.Capture(f.EM, f.Battle);
            ulong scope = Instance(f, f.Mei, order);
            uint toma = f.EM.GetComponentData<CardRuntimeID>(f.Toma).Value;
            uint harun = f.EM.GetComponentData<CardRuntimeID>(f.Harun).Value;

            Signal(f, BattleEventType.TurnStarted, f.Mei, f.Toma,
                flow: new FlowPayload { HasTurn = true, Turn = 1, TurnSide = BattleSide.SideB });
            Drain(f);
            Assert.That(f.HP(f.Toma), Is.EqualTo(700));
            Signal(f, BattleEventType.TurnStarted, f.Mei, f.Toma,
                flow: new FlowPayload { HasTurn = true, Turn = 2, TurnSide = BattleSide.SideA });
            Drain(f);
            Assert.That(f.HP(f.Toma), Is.EqualTo(730));
            Assert.That(Read(f, scope, "Pending", GameplayValueType.Float, harun, true).Float, Is.EqualTo(15));

            snapshot.Restore(f.EM);
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Karathos), Is.True);
            Assert.That(BehaviourRegistration.TryFind(f.EM, f.Harun, disabled, out _, out var restored), Is.True);
            Assert.That(restored.Activation, Is.EqualTo(BehaviourActivation.Disabled));
            Assert.That(Instance(f, f.Mei, order), Is.EqualTo(scope));
            Assert.That(Read(f, scope, "Pending", GameplayValueType.Float, toma, true).Float, Is.EqualTo(30));
            Signal(f, BattleEventType.TurnStarted, f.Mei, f.Toma,
                flow: new FlowPayload { HasTurn = true, Turn = 2, TurnSide = BattleSide.SideA });
            Drain(f);
            Assert.That(f.HP(f.Toma), Is.EqualTo(730));
            Assert.That(Read(f, scope, "Pending", GameplayValueType.Float, harun, true).Float, Is.EqualTo(15));
        }

        [Test]
        public void EffectGrantGetsItsOwnIdentityAndReadsItsFinalTallyOnRealExpiration()
        {
            using var content = new InterceptionTestContent();
            int apply = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution,
                "PushConst 1\nPushConst 5\nApplyEffect Attention\nEnd", TriggerOwnerType.Source);
            int tally = content.Add(BattleEventType.EffectApplied, BattleEventPhase.PostResolution,
                "PushConst 25\nStoreMemory Effect Tally Float\nEnd", TriggerOwnerType.Target, 0,
                new EventConditionDefinition { Type = ConditionType.FromOwnOrigin });
            int expire = content.Add(BattleEventType.EffectExpired, BattleEventPhase.PostResolution,
                "SelectTarget Self\nLoadMemory Origin Tally Float\nDealFlatDamage\nEnd", TriggerOwnerType.Target);
            content.Behaviour(tally).Triggers.Add(content.Behaviour(expire).Triggers[0]);
            content.EffectBehaviour = tally;
            content.EffectMemory.Add(Float("Tally"));
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            if (!f.EM.HasBuffer<BehaviourReference>(f.Enemy))
                f.EM.AddBuffer<BehaviourReference>(f.Enemy);
            Attach(f, f.Mei, apply);

            Signal(f, BattleEventType.TestEvent, f.Mei, f.Enemy);
            Drain(f);
            ulong effect = f.EM.GetBuffer<ActiveEffect>(f.Enemy)[0].InstanceID;
            Assert.That(effect, Is.Not.Zero);
            Assert.That(Read(f, effect, "Tally", GameplayValueType.Float).Float, Is.EqualTo(25));

            var duration = f.World.CreateSystem<EffectDurationProcessingSystem>();
            f.EM.AddComponent<Archeus.Battle.Components.Tags.EffectDurationsProcessingTag>(f.Battle);
            duration.Update(f.World.Unmanaged);
            Drain(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(975));
            Assert.That(Store(f).TryGetScope(effect, out _), Is.False);
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Enemy).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<BehaviourReference>(f.Enemy).Length, Is.Zero);
        }

        [Test]
        public void PlacedSkillCanRetireAndDisposeItsScopeAfterItsLastProgram()
        {
            using var content = new InterceptionTestContent();
            int expire = content.Add(BattleEventType.SkillExpired, BattleEventPhase.PostResolution,
                "SelectTarget AllEnemies\nLoadMemory Origin Tally Float\nDealFlatDamage\nEnd", TriggerOwnerType.Target);
            content.SkillBehaviour = expire;
            content.SkillMemory.Add(Float("Tally", 32));
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            var registry = f.EM.GetComponentData<Archeus.Battle.Components.Core.BattleContentRegistry>(f.Battle)
                .BattleRegistryReference;
            var ecb = new EntityCommandBuffer(Allocator.Temp);
            CardEntityBuilder.CreateSkillEntity(ecb, new CardEntityComponents
            {
                Battle = f.Battle, Owner = f.Player, DefinitionID = InterceptionTestContent.TestSkillID,
                RuntimeID = 901, SideAssignment = f.EM.GetComponentData<BattleSideAssignment>(f.Player),
            }, ref registry.Value.Skills[0]);
            ecb.Playback(f.EM);
            ecb.Dispose();
            using var skills = f.EM.CreateEntityQuery(typeof(Archeus.Battle.Components.Tags.SkillTag));
            Entity skill = skills.GetSingletonEntity();
            f.EM.GetBuffer<BattleParticipant>(f.Player).Add(new BattleParticipant { Card = skill, Position = FieldPosition.SkillSlot1 });
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Enemy);
            Drain(f);

            ulong id = f.EM.GetComponentData<CardMemoryScope>(skill).ID;
            f.EM.SetComponentData(f.Enemy, new CurrentHealth { Value = 25 });
            Assert.That(Store(f).ExpireSkill(skill), Is.True);
            Assert.That(Store(f).ExpireSkill(skill), Is.False);
            Drain(f);
            Assert.That(CharacterLifecycle.IsDead(f.EM, f.Enemy), Is.True);
            var death = f.EM.GetComponentData<Dead>(f.Enemy).LastDeath;
            Assert.That(death.ResponsibleCardID, Is.EqualTo(901));
            Assert.That(death.ResponsibleCharacterID, Is.Zero);
            Assert.That(death.ResponsibleProvider.ID, Is.EqualTo(id));
            Assert.That(death.ResponsibleProvider.Kind, Is.EqualTo(GameplayMemoryScopeKind.Skill));
            Assert.That(Store(f).TryGetScope(id, out _), Is.False);
        }

        [Test]
        public void RemovingARegistrationRejectsAnAlreadyQueuedRequestForItsStableIdentity()
        {
            using var content = new InterceptionTestContent();
            int behaviour = content.Add(BattleEventType.TurnStarted, BattleEventPhase.PreResolution, Increment);
            content.Behaviour(behaviour).Memory.Add(Integer("Uses"));
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            int first = Attach(f, f.Mei, behaviour, new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = 1 });
            int second = Attach(f, f.Mei, behaviour, new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = 2 });
            var ownerID = f.EM.GetComponentData<CardRuntimeID>(f.Mei).Value;
            uint frameID = f.EM.GetComponentData<BattleEventFrameIDCounter>(f.Battle).NextID;
            Signal(f, BattleEventType.TestEvent, f.Mei, f.Mei);
            f.EM.GetBuffer<BehaviourExecutionRequest>(f.Battle).Add(new BehaviourExecutionRequest
            {
                Phase = BattleEventPhase.PreResolution, Owner = f.Mei, Source = f.Mei, Target = f.Mei,
                OwnerRuntimeID = ownerID, BehaviourIndex = behaviour, RegistrationIndex = first,
                EmissionContext = new EventEmissionContext { CurrentFrameID = frameID },
            });
            Assert.That(BehaviourRegistration.UnregisterOrigin(f.EM, f.Battle, f.Mei,
                new BehaviourOrigin { Kind = BehaviourOriginKind.Effect, InstanceID = 1 }), Is.EqualTo(1));
            int third = Attach(f, f.Mei, behaviour);
            Drain(f);
            Assert.That(Read(f, Instance(f, f.Mei, second), "Uses", GameplayValueType.Integer).Integer, Is.Zero);
            Assert.That(Read(f, Instance(f, f.Mei, third), "Uses", GameplayValueType.Integer).Integer, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BakingRejectsUndeclaredSlotsAndInvalidLifecycleConfigurations(bool lifecycle)
        {
            using var content = new InterceptionTestContent();
            int definition = content.Add(BattleEventType.TestEvent, BattleEventPhase.PostResolution, Increment);
            if (lifecycle)
            {
                content.Behaviour(definition).Memory.Add(Integer("Uses"));
                content.Behaviour(definition).Triggers[0].OwnerLifecycle = OwnerLifecycleRequirement.OwnCommittedDeath;
            }
            Assert.That(() => content.Bake(), Throws.TypeOf<FormatException>());
        }
    }
}
