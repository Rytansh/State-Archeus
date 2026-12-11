using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Buffers.VM;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Snapshots;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class CausalSettlementTests
    {
        private const string Interrupt = "TryInterrupt\nEnd";
        private const string Count = "PushConst 1\nStoreState 0\nEnd";
        private const string Damage = "PushConst 1\nDealDamage\n";
        private const string Apply = "PushConst 5\nPushConst 1\nApplyEffect Attention\n";

        private static void Attach(SchedulerTestFixture f, Entity actor, int index)
        {
            if (!f.EM.HasBuffer<BehaviourReference>(actor))
                f.EM.AddBuffer<BehaviourReference>(actor);
            f.EM.GetBuffer<BehaviourReference>(actor)
                .Add(new BehaviourReference { BehaviourIndex = index });
            f.EM.GetBuffer<BehaviourRuntimeState>(actor).Add(default);
        }

        private static void PlanProgram(
            SchedulerTestFixture f,
            int program,
            ActionTargetMode targetMode = ActionTargetMode.SingleEnemy
        )
        {
            f.EM.AddBuffer<ActionProgramBinding>(f.Toma)
                .Add(
                    new ActionProgramBinding
                    {
                        Type = CharacterActionType.SuperchargedAttack,
                        DefinitionID = 11,
                        EnergyCost = 5,
                        TargetMode = targetMode,
                        ProgramIndex = program,
                    }
                );
            f.Plan(
                f.Toma,
                targetMode == ActionTargetMode.SingleEnemy ? f.Enemy : Entity.Null,
                CharacterActionType.SuperchargedAttack,
                11
            );
            f.Commit();
        }

        private static void AssertSettled(SchedulerTestFixture f)
        {
            Assert.That(ActionQueueService.IsSettled(f.EM, f.Battle), Is.True);
            Assert.That(
                f.EM.GetComponentData<ActionSchedulerState>(f.Battle).Failure,
                Is.EqualTo(SchedulerFailure.None)
            );
            Assert.That(f.EM.GetBuffer<ActionControlRequest>(f.Battle).Length, Is.Zero);
        }

        [Test]
        public void DamageInterruptionOutcomeAndItsEffectSettleBeforeTheVmTail()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program(Damage + "SelectTarget Self\n" + Apply + "End");
            int interrupt = content.Add(
                BattleEventType.DamageRequested,
                BattleEventPhase.Interception,
                Interrupt,
                TriggerOwnerType.Source
            );
            int react = content.Add(
                BattleEventType.InterruptionOccurred,
                BattleEventPhase.PostResolution,
                "SelectTarget Self\nPushConst 11\nPushConst 1\nApplyEffect Attention\nEnd",
                TriggerOwnerType.Source
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Toma, interrupt);
            Attach(f, f.Toma, react);
            PlanProgram(f, attack);
            f.RunAction();
            AssertSettled(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(1000));
            var effects = f.EM.GetBuffer<ActiveEffect>(f.Toma);
            Assert.That(effects.Length, Is.EqualTo(2));
            Assert.That(effects[0].RemainingDuration, Is.EqualTo(11));
            Assert.That(effects[1].RemainingDuration, Is.EqualTo(5));
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome,
                Is.EqualTo(ActionOutcome.Completed)
            );
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InterruptedEffectLeavesSubsequentInstructionsValid(bool nullified)
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program(Apply + Damage + "SelectTarget Self\n" + Apply + "End");
            int preventEffect = content.Add(
                BattleEventType.EffectApplicationRequested,
                BattleEventPhase.Interception,
                Interrupt,
                TriggerOwnerType.Target
            );
            int nullifyDamage = content.Add(
                BattleEventType.DamageResolved,
                BattleEventPhase.PreResolution,
                "PushConst 0\nModifyEventValue DamageFinal\nEnd",
                TriggerOwnerType.Target
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Enemy, preventEffect);
            if (nullified)
                Attach(f, f.Enemy, nullifyDamage);
            PlanProgram(f, attack);
            f.RunAction();
            AssertSettled(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(nullified ? 1000 : 980));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Enemy).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Toma).Length, Is.EqualTo(1));
            Assert.That(
                f.EM.GetComponentData<BattleOperationIDCounter>(f.Battle).NextID,
                Is.EqualTo(4)
            );
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome,
                Is.EqualTo(ActionOutcome.Completed)
            );
        }

        [Test]
        public void IncomingAreaAttackCanBeInterruptedByAnIntendedTargetBeforeEnergyIsSpent()
        {
            using var content = new InterceptionTestContent();
            int program = content.Program(Damage + "End");
            int interrupt = content.Add(
                BattleEventType.ActionAttemptStarted,
                BattleEventPhase.Interception,
                Interrupt,
                TriggerOwnerType.Any,
                0,
                new EventConditionDefinition { Type = ConditionType.OwnerIsActionTarget },
                new EventConditionDefinition { Type = ConditionType.SourceIsEnemy }
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            var second = f.Actor(201, 5, f.Opponent);
            Attach(f, second, interrupt);
            PlanProgram(f, program, ActionTargetMode.AllEnemies);
            f.RunAction();
            AssertSettled(f);
            Assert.That(f.HP(second), Is.EqualTo(1000));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(1000));
            Assert.That(f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Toma).Value, Is.EqualTo(5));
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome,
                Is.EqualTo(ActionOutcome.Interrupted)
            );
        }

        [Test]
        public void CancelledScopeRejectsTransitiveAndLateWorkAcrossSnapshotRestore()
        {
            using var content = new InterceptionTestContent();
            int interrupt = content.Add(
                BattleEventType.ActionAttemptStarted,
                BattleEventPhase.Interception,
                Interrupt
            );
            int mutate = content.Add(
                BattleEventType.TurnStarted,
                BattleEventPhase.PreResolution,
                Count
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, interrupt);
            Attach(f, f.Harun, mutate);
            f.Plan(f.Toma, f.Enemy);
            f.Commit();
            f.Dispatch.Update(f.World.Unmanaged);
            var rootEvents = f.EM.GetBuffer<BattleEvent>(f.Battle);
            var attempt = rootEvents[0];
            var action = attempt.Validity;
            // Simulate two native producers registering operations before their outer scope settles.
            var secondary = CausalScope.Operation(1);
            var nested = CausalScope.Operation(2);
            f.EM.SetComponentData(f.Battle, new BattleOperationIDCounter { NextID = 3 });
            var scopes = f.EM.GetBuffer<CausalScopeRecord>(f.Battle);
            scopes.Add(
                new CausalScopeRecord
                {
                    Scope = secondary,
                    Parent = action,
                    State = ValidityState.Waiting,
                }
            );
            scopes.Add(
                new CausalScopeRecord
                {
                    Scope = nested,
                    Parent = secondary,
                    State = ValidityState.Waiting,
                }
            );
            rootEvents.Insert(
                0,
                new BattleEvent
                {
                    Type = BattleEventType.EffectApplicationRequested,
                    Scope = BattleEventScope.Targeted,
                    Source = f.Mei,
                    Target = f.Harun,
                    Validity = nested,
                    ExecutionData = new EventExecutionData { OperationID = 2 },
                    Payload = new EventPayload
                    {
                        Effect = new EffectPayload
                        {
                            EffectIndex = 0,
                            Strength = 1,
                            Duration = 5,
                        },
                    },
                }
            );
            rootEvents.Insert(
                0,
                new BattleEvent
                {
                    Type = BattleEventType.DamageRequested,
                    Scope = BattleEventScope.Targeted,
                    Source = f.Mei,
                    Target = f.Enemy,
                    Validity = secondary,
                    ExecutionData = new EventExecutionData { OperationID = 1 },
                    Payload = new EventPayload
                    {
                        Damage = new DamagePayload { AttackMultiplier = 1 },
                    },
                }
            );
            rootEvents.Add(
                new BattleEvent
                {
                    Type = BattleEventType.EffectApplicationRequested,
                    Scope = BattleEventScope.Targeted,
                    Source = f.Mei,
                    Target = f.Enemy,
                    Payload = new EventPayload
                    {
                        Effect = new EffectPayload
                        {
                            EffectIndex = 0,
                            Strength = 1,
                            Duration = 5,
                        },
                    },
                }
            );
            var control = f.Control(ActionControlKind.ExtraTurn, f.Harun);
            control.FrameID = 123;
            control.Validity = nested;
            Assert.That(
                ActionControlProcessor.Enqueue(f.EM, f.Battle, control, out ulong requestID),
                Is.True
            );
            f.Events.Update(f.World.Unmanaged);
            AssertSettled(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(1000));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Harun).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Enemy).Length, Is.EqualTo(1));
            Assert.That(f.EM.GetBuffer<PendingContextTransition>(f.Battle).Length, Is.Zero);
            Assert.That(
                f.EM.GetBuffer<ActionControlResult>(f.Battle)[1].RequestID,
                Is.EqualTo(requestID)
            );
            Assert.That(f.EM.GetBuffer<ActionControlResult>(f.Battle)[1].Accepted, Is.False);

            // The ordinary interpreter also guards a VM returning with an invalid enclosing scope.
            // No runtime blob is needed because it must settle before reaching its instructions.
            var vm = new AbilityExecutionFrame { BehaviourOwner = f.Harun };
            var execution = new AbilityExecutionContext
            {
                Entities = f.EM,
                Battle = f.Battle,
                EmissionContext = new EventEmissionContext { Validity = nested },
            };
            Assert.That(
                AbilityInterpreter.Execute(ref vm, ref execution, ref attempt).Status,
                Is.EqualTo(AbilityExecutionStatus.Completed)
            );
            Assert.That(vm.StepsExecuted, Is.Zero);
            var snapshot = BattleStateSnapshot.Capture(f.EM, f.Battle);
            for (int replay = 0; replay < 2; replay++)
            {
                // Change owner and ingress route after cancellation. Scope identity still controls validity.
                f.EM.GetBuffer<BattleEvent>(f.Battle)
                    .Add(
                        new BattleEvent
                        {
                            Type = BattleEventType.TurnStarted,
                            Scope = BattleEventScope.Global,
                            Source = f.Mei,
                            Validity = action,
                        }
                    );
                var chains = f.EM.GetBuffer<ChainedBattleEvent>(f.Battle);
                BattleEventEmitter.EmitConsequenceEvent(
                    new BattleEvent
                    {
                        Type = BattleEventType.TurnStarted,
                        Scope = BattleEventScope.Global,
                        Source = f.Enemy,
                    },
                    ref chains,
                    new EventEmissionContext { Validity = nested }
                );
                f.EM.GetBuffer<BehaviourExecutionRequest>(f.Battle)
                    .Add(
                        new BehaviourExecutionRequest
                        {
                            Owner = f.Harun,
                            EmissionContext = new EventEmissionContext
                            {
                                Validity = nested,
                                CurrentFrameID = 123,
                            },
                        }
                    );
                Assert.That(
                    ActionControlProcessor.Enqueue(f.EM, f.Battle, control, out _),
                    Is.False
                );
                f.Events.Update(f.World.Unmanaged);
                AssertSettled(f);
                Assert.That(
                    f.EM.GetBuffer<BehaviourRuntimeState>(f.Harun)[0].Memory.Length,
                    Is.Zero
                );
                Assert.That(
                    CausalValidity.State(f.EM, f.Battle, nested),
                    Is.EqualTo(ValidityState.Invalid)
                );
                // Previously accepted deferred items are checked again at their commit boundary.
                var queued = f.Control(ActionControlKind.Append, f.Harun).Action;
                queued.QueueActionID = 232;
                queued.ContextID = f.ContextID;
                queued.Validity = nested;
                f.EM.GetBuffer<PlannedAction>(f.Context).Add(queued);
                f.EM.GetBuffer<PendingContextTransition>(f.Battle)
                    .Add(
                        new PendingContextTransition
                        {
                            Parent = f.Context,
                            Character = f.Harun,
                            Player = f.Player,
                            Type = AttackingStageExecutionType.ExtraTurn,
                            Validity = nested,
                        }
                    );
                uint context = f.ContextID;
                f.Phases.Update(f.World.Unmanaged);
                f.Dispatch.Update(f.World.Unmanaged);
                Assert.That(f.ContextID, Is.EqualTo(context));
                Assert.That(f.EM.GetBuffer<PendingContextTransition>(f.Battle).Length, Is.Zero);
                Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.Zero);
                Assert.That(f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle).Length, Is.EqualTo(1));
                snapshot.Restore(f.EM);
            }
        }

        [Test]
        public void DeclinedInterceptionPreservesDamageAndRandomStream()
        {
            using var content = new InterceptionTestContent();
            int decline = content.Add(
                BattleEventType.ActionAttemptStarted,
                BattleEventPhase.Interception,
                "LoadState 0\nJumpIfFalse skip\nTryInterrupt\nskip:\nEnd"
            );
            using var baseline = new SchedulerTestFixture(false, contentFactory: content.Bake);
            using var tested = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(tested, tested.Karathos, decline);
            foreach (var f in new[] { baseline, tested })
            {
                var stats = f.EM.GetComponentData<CharacterRuntimeStatBaseline>(f.Toma);
                stats.CritRATE = 50;
                stats.CritDMG = 100;
                f.EM.SetComponentData(f.Toma, stats);
                f.Plan(f.Toma, f.Enemy);
                f.Commit();
                f.RunAction();
                AssertSettled(f);
            }
            Assert.That(tested.HP(tested.Enemy), Is.EqualTo(baseline.HP(baseline.Enemy)));
            var actual = tested.EM.GetComponentData<BattleRNG>(tested.Battle);
            var expected = baseline.EM.GetComponentData<BattleRNG>(baseline.Battle);
            Assert.That(actual.StateA, Is.EqualTo(expected.StateA));
            Assert.That(actual.StateB, Is.EqualTo(expected.StateB));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OrdinaryBehaviourCanOptIntoRestrictedAttempts(
            bool liftRestrictionBeforeDispatch
        )
        {
            using var content = new InterceptionTestContent();
            int queue = content.Add(
                BattleEventType.ActionPerformed,
                BattleEventPhase.PostResolution,
                "RequestActionControl InsertNext SuperchargedAttack 0 ObserveRestricted\nEnd",
                conditions: new[]
                {
                    new EventConditionDefinition
                    {
                        Type = ConditionType.RuntimeIDEquals,
                        Target = ConditionTarget.Source,
                        ReferenceID = 101,
                    },
                }
            );
            int performed = content.Add(
                BattleEventType.ActionPerformed,
                BattleEventPhase.PreResolution,
                Count,
                TriggerOwnerType.Source
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, queue);
            Attach(f, f.Karathos, performed);
            f.EM.SetComponentData(f.Karathos, new ActionEligibility { AutomaticMask = 0 });
            f.Plan(f.Toma, f.Enemy);
            f.Commit();
            f.RunAction();
            var pending = f.EM.GetBuffer<PlannedAction>(f.Context);
            Assert.That(pending.Length, Is.EqualTo(1));
            Assert.That(pending[0].Interception.IsSet, Is.False);
            var invalid = f.Control(ActionControlKind.Append, f.Karathos, f.Karathos);
            invalid.Action.RestrictedAttempt = RestrictedAttemptPolicy.ObserveRestricted;
            var defaultPolicy = f.Control(ActionControlKind.Append, f.Karathos);
            f.Apply(invalid);
            f.Apply(defaultPolicy);
            Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.EqualTo(1));
            if (liftRestrictionBeforeDispatch)
                f.EM.SetComponentData(
                    f.Karathos,
                    new ActionEligibility
                    {
                        AutomaticMask = ActionEligibility.Mask(
                            CharacterActionType.SuperchargedAttack
                        ),
                    }
                );
            f.RunAction();
            AssertSettled(f);
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[1].Outcome,
                Is.EqualTo(
                    liftRestrictionBeforeDispatch
                        ? ActionOutcome.Completed
                        : ActionOutcome.Restricted
                )
            );
            Assert.That(
                f.EM.GetBuffer<BehaviourRuntimeState>(f.Karathos)[1].Memory.Length,
                Is.EqualTo(liftRestrictionBeforeDispatch ? 1 : 0)
            );
            Assert.That(
                f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Karathos).Value,
                Is.EqualTo(liftRestrictionBeforeDispatch ? 0 : 5)
            );
        }
    }
}
