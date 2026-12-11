using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Snapshots;
using Archeus.Battle.Systems.Effects;
using Archeus.Battle.VM.Execution;
using NUnit.Framework;
using Unity.Entities;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class EventInterruptionTests
    {
        private const BattleEventType Attempt = BattleEventType.ActionAttemptStarted;
        private const BattleEventPhase Intercept = BattleEventPhase.Interception;
        private const CharacterActionType Super = CharacterActionType.SuperchargedAttack;
        private const string Count = "LoadState 0\nPushConst 1\nAdd\nStoreState 0\nEnd";
        private const string Grant =
            "SelectTarget Self\nPushConst 5\nPushConst 1\nApplyEffect Attention\nEnd";

        private static void Attach(SchedulerTestFixture f, Entity actor, int behaviour)
        {
            if (!f.EM.HasBuffer<BehaviourReference>(actor))
                f.EM.AddBuffer<BehaviourReference>(actor);
            f.EM.GetBuffer<BehaviourReference>(actor)
                .Add(new BehaviourReference { BehaviourIndex = behaviour });
            f.EM.GetBuffer<BehaviourRuntimeState>(actor).Add(default);
        }

        private static void Initiative(SchedulerTestFixture f, Entity actor, float initiative)
        {
            var stats = f.EM.GetComponentData<CharacterRuntimeStatBaseline>(actor);
            stats.Initiative = initiative;
            f.EM.SetComponentData(actor, stats);
        }

        private static void Restrict(SchedulerTestFixture f)
        {
            f.EM.SetComponentData(
                f.Karathos,
                new ActionEligibility { AutomaticMask = 0, ManualMask = 0 }
            );
        }

        private static EventConditionDefinition Actor(
            uint runtimeID,
            ConditionTarget target = ConditionTarget.Source
        ) =>
            new EventConditionDefinition
            {
                Type = ConditionType.RuntimeIDEquals,
                Target = target,
                ReferenceID = runtimeID,
            };

        private static void Settled(SchedulerTestFixture f)
        {
            Assert.That(ActionQueueService.IsSettled(f.EM, f.Battle), Is.True);
            Assert.That(
                f.EM.GetComponentData<ActionSchedulerState>(f.Battle).Failure,
                Is.EqualTo(SchedulerFailure.None)
            );
            Assert.That(f.EM.GetBuffer<ActionControlRequest>(f.Battle).Length, Is.Zero);
        }

        public enum Replacement
        {
            Performs,
            RestrictedBeforeInsert,
            RestrictedAfterInsert,
            Interrupted,
            AnotherWinner,
        }

        [TestCase(Replacement.Performs)]
        [TestCase(Replacement.RestrictedBeforeInsert)]
        [TestCase(Replacement.RestrictedAfterInsert)]
        [TestCase(Replacement.Interrupted)]
        [TestCase(Replacement.AnotherWinner)]
        public void AuthoredPassiveProtectsEnergyAndRewardsOnlyItsSurvivingAttempt(
            Replacement scenario
        )
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program("PushConst 2\nDealDamage\nEnd");
            int other = content.Add(
                Attempt,
                Intercept,
                "TryInterrupt\nEnd",
                TriggerOwnerType.Any,
                -100,
                Actor(scenario == Replacement.Interrupted ? 103u : 101u)
            );
            int observed = content.Add(
                BattleEventType.InterruptionOccurred,
                BattleEventPhase.PostResolution,
                Count
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, 0);
            Attach(f, f.Toma, observed);
            if (scenario == Replacement.AnotherWinner || scenario == Replacement.Interrupted)
            {
                Attach(f, f.Enemy, other);
                Initiative(f, f.Enemy, 50);
            }
            f.EM.AddBuffer<ActionProgramBinding>(f.Karathos)
                .Add(
                    new ActionProgramBinding
                    {
                        Type = Super,
                        DefinitionID = 917,
                        EnergyCost = 5,
                        TargetMode = ActionTargetMode.SingleEnemy,
                        ProgramIndex = attack,
                    }
                );
            if (scenario == Replacement.RestrictedBeforeInsert)
                Restrict(f);
            f.EM.SetComponentData(f.Karathos, new HeldSuperchargedEnergy { Value = 7 });
            f.Plan(f.Toma, f.Enemy, Super);
            f.Commit();
            f.RunAction();
            Settled(f);
            var history = f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle);
            Assert.That(history[0].Outcome, Is.EqualTo(ActionOutcome.Interrupted));
            Assert.That(f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Toma).Value, Is.EqualTo(5));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Karathos).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Toma)[0].Memory[0], Is.EqualTo(1));
            var pending = f.EM.GetBuffer<PlannedAction>(f.Context);
            if (scenario == Replacement.AnotherWinner)
            {
                Assert.That(pending.Length, Is.Zero);
                Assert.That(
                    f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Karathos).Value,
                    Is.EqualTo(7)
                );
                return;
            }
            Assert.That(pending.Length, Is.EqualTo(1));
            Assert.That(pending[0].Source, Is.EqualTo(f.Karathos));
            Assert.That(pending[0].InheritedSource, Is.EqualTo(f.Toma));
            Assert.That(pending[0].DefinitionID, Is.EqualTo(917));
            Assert.That(pending[0].PrimaryTarget, Is.EqualTo(f.Enemy));
            Assert.That(pending[0].Interception.InterruptedFrameID, Is.Not.Zero);
            if (scenario == Replacement.RestrictedAfterInsert)
                Restrict(f);
            f.RunAction();
            Settled(f);
            history = f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle);
            var expected =
                scenario == Replacement.Performs ? ActionOutcome.Completed
                : scenario == Replacement.Interrupted ? ActionOutcome.Interrupted
                : ActionOutcome.Restricted;
            Assert.That(history.Length, Is.EqualTo(2));
            Assert.That(history[1].Outcome, Is.EqualTo(expected));
            Assert.That(history[1].ExecutionID, Is.Not.EqualTo(history[0].ExecutionID));
            Assert.That(history[1].CausingExecutionID, Is.EqualTo(history[0].ExecutionID));
            Assert.That(f.HP(f.Enemy), Is.EqualTo(scenario == Replacement.Performs ? 920 : 1000));
            Assert.That(
                f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Karathos).Value,
                Is.EqualTo(scenario == Replacement.Performs ? 2 : 7)
            );
            Assert.That(f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Toma).Value, Is.EqualTo(5));
            Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.Zero);
            var attention = f.EM.GetBuffer<ActiveEffect>(f.Karathos);
            Assert.That(attention.Length, Is.EqualTo(scenario == Replacement.Interrupted ? 0 : 4));
            foreach (var stack in attention)
            {
                Assert.That(stack.EffectIndex, Is.Zero);
                Assert.That(stack.Stacks, Is.EqualTo(1));
                Assert.That(stack.RemainingDuration, Is.EqualTo(5));
                Assert.That(stack.Source, Is.EqualTo(f.Karathos));
            }
            if (scenario == Replacement.Performs)
            {
                var durations = f.World.CreateSystem<EffectDurationProcessingSystem>();
                for (int turn = 1; turn <= 5; turn++)
                {
                    f.EM.AddComponent<Archeus.Battle.Components.Tags.EffectDurationsProcessingTag>(
                        f.Battle
                    );
                    durations.Update(f.World.Unmanaged);
                    var remaining = f.EM.GetBuffer<ActiveEffect>(f.Karathos);
                    Assert.That(remaining.Length, Is.EqualTo(turn < 5 ? 4 : 0));
                    if (turn < 5)
                        Assert.That(remaining[0].RemainingDuration, Is.EqualTo(5 - turn));
                }
            }
        }

        [TestCase(false, false, 100u)]
        [TestCase(true, false, 103u)]
        [TestCase(true, true, 100u)]
        public void EffectiveInitiativeOutranksPriorityAndADeclineFallsThrough(
            bool modified,
            bool decline,
            uint winner
        )
        {
            using var content = new InterceptionTestContent();
            int sooner = content.Add(Attempt, Intercept, "TryInterrupt\nEnd", priority: 100);
            int later = content.Add(
                Attempt,
                Intercept,
                decline
                    ? "LoadState 0\nJumpIfFalse skip\nTryInterrupt\nskip:\nEnd"
                    : "TryInterrupt\nEnd",
                priority: -100
            );
            int observe = content.Add(
                BattleEventType.InterruptionOccurred,
                BattleEventPhase.PostResolution,
                Count,
                TriggerOwnerType.Source
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, later);
            Attach(f, f.Mei, sooner);
            Attach(f, f.Mei, observe);
            Attach(f, f.Karathos, observe);
            Initiative(f, f.Mei, 10);
            Initiative(f, f.Karathos, 10);
            if (modified)
                f.EM.GetBuffer<ActiveEffect>(f.Karathos)
                    .Add(new ActiveEffect { EffectIndex = 1, Strength = 1 });
            f.Plan(f.Toma, f.Enemy, Super);
            var snapshot = BattleStateSnapshot.Capture(f.EM, f.Battle);
            string hash = null;
            for (int replay = 0; replay < 2; replay++)
            {
                f.Commit();
                f.RunAction();
                Settled(f);
                var chosen = winner == 100 ? f.Mei : f.Karathos;
                var loser = winner == 100 ? f.Karathos : f.Mei;
                Assert.That(
                    f.EM.GetBuffer<BehaviourRuntimeState>(chosen)[1].Memory[0],
                    Is.EqualTo(1)
                );
                Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(loser)[1].Memory.Length, Is.Zero);
                Assert.That(f.EM.GetBuffer<ActionControlResult>(f.Battle).Length, Is.EqualTo(1));
                string actual = snapshot.ComputeCurrentHash(f.EM);
                if (hash == null)
                    hash = actual;
                Assert.That(actual, Is.EqualTo(hash));
                snapshot.Restore(f.EM);
                f.Snapshot.Open();
            }
        }

        [Test]
        public void ActionCancellationPrecedesOtherOwnersStateDamageEffectsAndChildControls()
        {
            using var content = new InterceptionTestContent();
            int winner = content.Add(Attempt, Intercept, "TryInterrupt\nEnd");
            int pre = content.Add(
                Attempt,
                BattleEventPhase.PreResolution,
                "PushConst 1\nStoreState 0\nRequestActionControl ExtraTurn\nRequestActionControl ExtraAction\n"
                    + "RequestActionControl Append NormalAttack\nPushConst 1\nDealDamage\n"
                    + Grant
            );
            int post = content.Add(Attempt, BattleEventPhase.PostResolution, Count);
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, winner);
            Attach(f, f.Harun, pre);
            Attach(f, f.Harun, post);
            f.Plan(f.Toma, f.Enemy, Super);
            f.Commit();
            f.Dispatch.Update(f.World.Unmanaged);
            // Exercise co-buffered dependent work even if its owner and queue position differ.
            var events = f.EM.GetBuffer<BattleEvent>(f.Battle);
            var attempt = events[0];
            events[0] = new BattleEvent
            {
                Type = BattleEventType.DamageRequested,
                Scope = BattleEventScope.Targeted,
                ActionData = attempt.ActionData,
                Source = f.Mei,
                Target = f.Enemy,
                Payload = new EventPayload { Damage = new DamagePayload { AttackMultiplier = 1 } },
            };
            events.Add(attempt);
            f.Events.Update(f.World.Unmanaged);
            Settled(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(1000));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Harun).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Harun)[0].Memory.Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Harun)[1].Memory.Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<PendingContextTransition>(f.Battle).Length, Is.Zero);
        }

        [Test]
        public void OperationInterruptionSettlesAoEAndItsWaitingVmButPreservesAnIndependentEffect()
        {
            using var content = new InterceptionTestContent();
            int attack = content.Program(
                "SelectTarget AllEnemies\nPushConst 1\nDealDamage\n" + Grant
            );
            int veto = content.Add(
                BattleEventType.DamageRequested,
                Intercept,
                "TryInterrupt\nEnd",
                TriggerOwnerType.Target
            );
            int sibling = content.Add(
                BattleEventType.ActionPerformed,
                BattleEventPhase.PreResolution,
                Grant
            );
            int observed = content.Add(
                BattleEventType.InterruptionOccurred,
                BattleEventPhase.PostResolution,
                Grant,
                TriggerOwnerType.Source
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            var secondTarget = f.Actor(201, 5, f.Opponent);
            Attach(f, secondTarget, veto);
            Attach(f, secondTarget, observed);
            Attach(f, f.Harun, sibling);
            f.EM.AddBuffer<ActionProgramBinding>(f.Toma)
                .Add(
                    new ActionProgramBinding
                    {
                        Type = Super,
                        TargetMode = ActionTargetMode.AllEnemies,
                        DefinitionID = 88,
                        EnergyCost = 5,
                        ProgramIndex = attack,
                    }
                );
            f.Plan(f.Toma, Entity.Null, Super, 88);
            f.Commit();
            f.RunAction();
            Settled(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(1000));
            Assert.That(f.HP(secondTarget), Is.EqualTo(1000));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Harun).Length, Is.EqualTo(1));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(secondTarget).Length, Is.EqualTo(1));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Toma).Length, Is.Zero);
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome,
                Is.EqualTo(ActionOutcome.Completed)
            );
            Assert.That(f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Toma).Value, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LowEnergyOrAnEnemyAttemptLeaveTheOriginalAttackAlone(bool enemy)
        {
            using var content = new InterceptionTestContent();
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, 0);
            if (enemy)
            {
                var request = f.Control(ActionControlKind.Append, f.Enemy, f.Toma);
                request.Action.CharacterAction = Super;
                f.Apply(request);
            }
            else
            {
                f.EM.SetComponentData(f.Karathos, new HeldSuperchargedEnergy { Value = 4 });
                f.Plan(f.Toma, f.Enemy, Super);
            }
            f.Commit();
            f.RunAction();
            Settled(f);
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome,
                Is.EqualTo(ActionOutcome.Completed)
            );
            Assert.That(
                f.EM.GetComponentData<HeldSuperchargedEnergy>(f.Karathos).Value,
                Is.EqualTo(enemy ? 5 : 4)
            );
            Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Karathos).Length, Is.Zero);
        }

        [Test]
        public void AnotherResponseOnTheSameWinnerCannotClaimTheReplacementReward()
        {
            using var content = new InterceptionTestContent();
            int additional = content.Add(
                BattleEventType.InterruptionOccurred,
                BattleEventPhase.PostResolution,
                "RequestActionControl Append SuperchargedAttack\nEnd",
                TriggerOwnerType.Source
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, 0);
            Attach(f, f.Karathos, additional);
            f.EM.SetComponentData(f.Karathos, new HeldSuperchargedEnergy { Value = 10 });
            f.Plan(f.Toma, f.Enemy, Super);
            f.Commit();
            f.RunAction();
            Assert.That(f.EM.GetBuffer<PlannedAction>(f.Context).Length, Is.EqualTo(2));
            f.RunAction();
            f.RunAction();
            Settled(f);
            Assert.That(f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle).Length, Is.EqualTo(3));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Karathos).Length, Is.EqualTo(4));
        }

        [TestCase("StoreState 0")]
        [TestCase("DealDamage")]
        [TestCase("ApplyEffect Attention")]
        [TestCase("ModifyEventValue DamageBase")]
        [TestCase("RequestActionControl ExtraTurn")]
        public void CandidateVmRejectsUnsafeExistingBytecodeBeforeAllocatingOrMutating(
            string instruction
        )
        {
            using var content = new InterceptionTestContent();
            int program = content.Program("PushConst 9\n" + instruction + "\nTryInterrupt\nEnd");
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            var memory = f.EM.GetBuffer<BehaviourRuntimeState>(f.Karathos);
            memory.Add(default);
            var frame = new AbilityExecutionFrame
            {
                ProgramIndex = program,
                Phase = Intercept,
                BehaviourOwner = f.Karathos,
            };
            frame.Targets.Add(f.Enemy);
            var evt = new BattleEvent
            {
                Type = Attempt,
                Source = f.Toma,
                Target = f.Enemy,
            };
            var vm = new AbilityExecutionContext
            {
                Entities = f.EM,
                Battle = f.Battle,
                StateBuffer = memory,
                StateIndex = 0,
                ContentRegistry = f
                    .EM.GetComponentData<BattleContentRegistry>(f.Battle)
                    .BattleRegistryReference,
            };
            var result = AbilityInterpreter.Execute(ref frame, ref vm, ref evt);
            Assert.That(result.Status, Is.EqualTo(AbilityExecutionStatus.Completed));
            Assert.That(memory[0].Memory.Length, Is.Zero);
            Assert.That(evt.Payload.Damage.BaseDamage, Is.Zero);
            Assert.That(f.EM.GetBuffer<ChainedBattleEvent>(f.Battle).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<ActionControlRequest>(f.Battle).Length, Is.Zero);
            Assert.That(
                f.EM.GetComponentData<BattleOperationIDCounter>(f.Battle).NextID,
                Is.EqualTo(1)
            );
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ArmedControlsCompeteAtTheSameBoundaryAndTheirExtrasRequireAPermittedAttempt(
            bool armedWins
        )
        {
            using var content = new InterceptionTestContent();
            int winner = content.Add(Attempt, Intercept, "TryInterrupt\nEnd");
            int observed = content.Add(
                BattleEventType.InterruptionOccurred,
                BattleEventPhase.PostResolution,
                Count,
                TriggerOwnerType.Source
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, winner);
            Attach(f, f.Karathos, observed);
            Attach(f, f.Mei, observed);
            Initiative(f, f.Mei, armedWins ? 10 : -1);
            var controls = f.EM.GetBuffer<ArmedActionControl>(f.Battle);
            controls.Add(
                new ArmedActionControl
                {
                    Request = f.Control(ActionControlKind.InterruptCurrent, f.Mei),
                }
            );
            controls.Add(
                new ArmedActionControl { Request = f.Control(ActionControlKind.ExtraTurn, f.Harun) }
            );
            f.Plan(f.Toma, f.Enemy, Super);
            f.Commit();
            f.RunAction();
            Settled(f);
            var mei = f.EM.GetBuffer<BehaviourRuntimeState>(f.Mei)[0].Memory;
            var karathos = f.EM.GetBuffer<BehaviourRuntimeState>(f.Karathos)[1].Memory;
            Assert.That(mei.Length, Is.EqualTo(armedWins ? 1 : 0));
            Assert.That(karathos.Length, Is.EqualTo(armedWins ? 0 : 1));
            Assert.That(f.EM.GetBuffer<PendingContextTransition>(f.Battle).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<ArmedActionControl>(f.Battle).Length, Is.Zero);
        }

        [Test]
        public void ReactionSuppressionLeavesTheAttackAndItsDamageIntact()
        {
            using var content = new InterceptionTestContent();
            int observe = content.Add(
                BattleEventType.DamageApplied,
                BattleEventPhase.PostResolution,
                Count
            );
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Enemy, observe);
            f.EM.AddBuffer<SuppressedReaction>(f.Enemy)
                .Add(
                    new SuppressedReaction
                    {
                        EventType = BattleEventType.DamageApplied,
                        Phase = BattleEventPhase.PostResolution,
                    }
                );
            f.Plan(f.Toma, f.Enemy, Super);
            f.Commit();
            f.RunAction();
            Settled(f);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(960));
            Assert.That(f.EM.GetBuffer<BehaviourRuntimeState>(f.Enemy)[0].Memory.Length, Is.Zero);
            Assert.That(
                f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle)[0].Outcome,
                Is.EqualTo(ActionOutcome.Completed)
            );
        }

        [Test]
        public void MutuallyReplacingAlliesShareTheExistingPerTurnDispatchLimit()
        {
            using var content = new InterceptionTestContent();
            using var f = new SchedulerTestFixture(false, contentFactory: content.Bake);
            Attach(f, f.Karathos, 0);
            Attach(f, f.Mei, 0);
            f.Plan(f.Toma, f.Enemy, Super);
            f.Commit();
            var scheduler = f.EM.GetComponentData<ActionSchedulerState>(f.Battle);
            scheduler.DispatchesThisTurn = ActionQueueAlgorithms.MaximumDispatchesPerTurn - 2;
            f.EM.SetComponentData(f.Battle, scheduler);
            f.RunAction();
            f.RunAction();
            f.RunAction();
            Assert.That(
                f.EM.GetComponentData<ActionSchedulerState>(f.Battle).Failure,
                Is.EqualTo(SchedulerFailure.DispatchLimit)
            );
            Assert.That(f.EM.GetBuffer<ActionOutcomeRecord>(f.Battle).Length, Is.EqualTo(2));
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Karathos).Length, Is.Zero);
            Assert.That(f.EM.GetBuffer<ActiveEffect>(f.Mei).Length, Is.Zero);
            Assert.That(f.HP(f.Enemy), Is.EqualTo(1000));
        }
    }
}
