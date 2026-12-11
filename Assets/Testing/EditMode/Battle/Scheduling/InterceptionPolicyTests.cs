using System;
using System.Collections.Generic;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Scheduling;
using Archeus.Battle.VM;
using NUnit.Framework;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class InterceptionPolicyTests
    {
        [Test]
        public void SerializedPhasesAndExistingOpcodesKeepTheirValues()
        {
            Assert.That((int)BattleEventPhase.PreResolution, Is.Zero);
            Assert.That((int)BattleEventPhase.Resolution, Is.EqualTo(1));
            Assert.That((int)BattleEventPhase.PostResolution, Is.EqualTo(2));
            Assert.That((int)AbilityOpcode.RequestActionControl, Is.EqualTo(23));
        }

        [TestCase(BattleEventType.ActionAttemptStarted, InterruptionScope.Action)]
        [TestCase(BattleEventType.DamageRequested, InterruptionScope.Operation)]
        [TestCase(BattleEventType.EffectApplicationRequested, InterruptionScope.Operation)]
        [TestCase(BattleEventType.ActionPerformed, InterruptionScope.None)]
        [TestCase(BattleEventType.DamageResolved, InterruptionScope.None)]
        [TestCase(BattleEventType.EffectApplied, InterruptionScope.None)]
        [TestCase(BattleEventType.InterruptionOccurred, InterruptionScope.None)]
        public void OnlyPrecommitBoundariesCanBeInterrupted(
            BattleEventType type,
            InterruptionScope scope
        ) => Assert.That(InterceptionPolicy.Scope(type), Is.EqualTo(scope));

        [TestCase(20, 103u, 4, 2, 19, 99u, 0, 0)]
        [TestCase(20, 100u, 4, 2, 20, 101u, 0, 0)]
        [TestCase(20, 100u, 1, 2, 20, 100u, 2, 0)]
        [TestCase(20, 100u, 1, 2, 20, 100u, 1, 3)]
        public void InitiativeThenRuntimeRegistrationAndTriggerGiveStrictOrdering(
            float ia,
            uint a,
            int ra,
            int ta,
            float ib,
            uint b,
            int rb,
            int tb
        )
        {
            Assert.That(
                InterceptionPolicy.CompareCandidates(ia, a, ra, ta, ib, b, rb, tb),
                Is.LessThan(0)
            );
            Assert.That(
                InterceptionPolicy.CompareCandidates(ib, b, rb, tb, ia, a, ra, ta),
                Is.GreaterThan(0)
            );
        }

        [TestCase("StoreState 0")]
        [TestCase("DealDamage")]
        [TestCase("ModifyEventValue DamageBase")]
        [TestCase("RequestActionControl ExtraTurn")]
        [TestCase("ApplyEffect Attention")]
        [TestCase("255")]
        [TestCase("SelectTarget 100")]
        public void BakerRejectsMutationsAndUnknownOpcodesEvenOnAnUnreachableBranch(
            string operation
        )
        {
            var effects = new Dictionary<uint, int>
            {
                { StableHash32.HashFromString("Attention"), 0 },
            };
            var code = AbilityProgramCompiler.Compile("End\n" + operation, effects);
            Assert.Throws<FormatException>(() =>
                AbilityProgramCompiler.ValidateTrigger(
                    BattleEventType.ActionAttemptStarted,
                    BattleEventPhase.Interception,
                    code,
                    "candidate"
                )
            );
        }

        [Test]
        public void ReadOnlyBranchesAndLegacyAtomicReplacementUseTheSameBoundary()
        {
            var code = AbilityProgramCompiler.Compile(
                "LoadState 0\nJumpIfTrue skip\nRequestActionControl ReplaceCurrent SuperchargedAttack\nskip:\nEnd",
                null
            );
            Assert.That(
                AbilityProgramCompiler.ValidateTrigger(
                    BattleEventType.ActionAttemptStarted,
                    BattleEventPhase.PreResolution,
                    code,
                    "legacy"
                ),
                Is.EqualTo(BattleEventPhase.Interception)
            );
            Assert.That(code[1].A, Is.EqualTo(3));
            Assert.That(
                AbilityOpcodeSemantics.AllowsInterception(AbilityOpcode.RequestActionControl, 263),
                Is.False
            );
        }

        [Test]
        public void OutcomeCanKeepAnInterruptedOperationWaitingWithoutChangingItsEnclosingOperation()
        {
            var settlement = new EventExecutionData { OperationID = 19, SettlesOperationID = 21 };
            Assert.That(settlement.HasSettlement(19), Is.True);
            Assert.That(settlement.HasSettlement(21), Is.True);
            Assert.That(settlement.HasSettlement(20), Is.False);
            Assert.That(default(EventExecutionData).HasSettlement(0), Is.False);
        }

        [Test]
        public void RestrictedAttemptPolicyIsExplicitAndOnlyAppliesToQueueInsertion()
        {
            var explicitPolicy = AbilityProgramCompiler.Compile(
                "RequestActionControl InsertNext SuperchargedAttack 0 ObserveRestricted",
                null
            );
            var legacy = AbilityProgramCompiler.Compile(
                "RequestActionControl InsertNext SuperchargedAttack",
                null
            );
            Assert.That(
                explicitPolicy[0].RestrictedAttempt,
                Is.EqualTo(RestrictedAttemptPolicy.ObserveRestricted)
            );
            Assert.That(
                legacy[0].RestrictedAttempt,
                Is.EqualTo(RestrictedAttemptPolicy.RejectRestricted)
            );
            Assert.Throws<FormatException>(() =>
                AbilityProgramCompiler.Compile(
                    "RequestActionControl ReplaceCurrent SuperchargedAttack 0 ObserveRestricted",
                    null
                )
            );
        }

        [TestCase("InterruptCurrent")]
        [TestCase("CancelCurrent")]
        [TestCase("ReplaceCurrent")]
        public void LegacyControlsCannotBeAuthoredOnCommittedEvents(string control)
        {
            var code = AbilityProgramCompiler.Compile(
                "RequestActionControl " + control + " SuperchargedAttack",
                null
            );
            Assert.Throws<FormatException>(() =>
                AbilityProgramCompiler.ValidateTrigger(
                    BattleEventType.DamageReceived,
                    BattleEventPhase.PostResolution,
                    code,
                    "late legacy control"
                )
            );
        }

        [Test]
        public void GenericInterruptionTakesItsScopeFromTheTrigger()
        {
            var code = AbilityProgramCompiler.Compile("TryInterrupt\nEnd", null);
            Assert.That(code[0].Flags, Is.EqualTo(AbilityInstructionFlags.None));
            Assert.That(
                AbilityProgramCompiler.ValidateTrigger(
                    BattleEventType.DamageRequested,
                    BattleEventPhase.Interception,
                    code,
                    "interrupt"
                ),
                Is.EqualTo(BattleEventPhase.Interception)
            );
            Assert.Throws<FormatException>(() =>
                AbilityProgramCompiler.ValidateTrigger(
                    BattleEventType.InterruptionOccurred,
                    BattleEventPhase.Interception,
                    code,
                    "late"
                )
            );
            Assert.Throws<FormatException>(() =>
                AbilityProgramCompiler.ValidateTrigger(
                    BattleEventType.DamageRequested,
                    BattleEventPhase.PostResolution,
                    code,
                    "late"
                )
            );
            Assert.Throws<FormatException>(() =>
                AbilityProgramCompiler.Compile("TryInterrupt 2", null)
            );
        }
    }
}
