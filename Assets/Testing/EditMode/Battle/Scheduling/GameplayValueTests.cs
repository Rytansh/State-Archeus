using System;
using System.Collections.Generic;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using NUnit.Framework;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class GameplayValueTests
    {
        [Test]
        public void IdentityComparisonKeepsAllSixtyFourBits()
        {
            var a = GameplayValue.FromID(GameplayValueType.Runtime, ulong.MaxValue - 1);
            var b = GameplayValue.FromID(GameplayValueType.Runtime, ulong.MaxValue);
            Assert.That(a.ID, Is.EqualTo(ulong.MaxValue - 1));
            Assert.That(a.TryCompare(b, MemoryComparison.Equal, out bool equal), Is.True);
            Assert.That(equal, Is.False);
            Assert.That(a.TryCompare(b, MemoryComparison.Greater, out _), Is.False);
            Assert.That(a.TryCompare(GameplayValue.FromID(GameplayValueType.Action, 1), MemoryComparison.Equal, out _), Is.False);
        }

        [Test]
        public void SignedIntegersAndFloatingTalliesKeepTheirOwnArithmetic()
        {
            Assert.That(GameplayValue.TryArithmetic(AbilityOpcode.Add, GameplayValue.FromInteger(16_777_216),
                GameplayValue.FromInteger(1), out var integer), Is.True);
            Assert.That(integer.Integer, Is.EqualTo(16_777_217));
            Assert.That(GameplayValue.TryArithmetic(AbilityOpcode.Sub, GameplayValue.FromFloat(75_123.5f),
                GameplayValue.FromFloat(75_000), out var overflow), Is.True);
            Assert.That(overflow.Float, Is.EqualTo(123.5f));
            Assert.That(GameplayValue.TryArithmetic(AbilityOpcode.Add, integer, overflow, out _), Is.False);
        }

        [Test]
        public void InvalidNumericOperationsFailExplicitly()
        {
            Assert.That(GameplayValue.TryArithmetic(AbilityOpcode.Add, GameplayValue.FromInteger(long.MaxValue),
                GameplayValue.FromInteger(1), out _), Is.False);
            Assert.That(GameplayValue.TryArithmetic(AbilityOpcode.Div, GameplayValue.FromInteger(0),
                GameplayValue.FromInteger(0), out _), Is.False);
            Assert.That(GameplayValue.TryArithmetic(AbilityOpcode.Div, GameplayValue.FromFloat(1),
                GameplayValue.FromFloat(0), out _), Is.False);
            Assert.That(GameplayValue.FromID(GameplayValueType.Character, (ulong)uint.MaxValue + 1).IsValid, Is.False);
        }

        [Test]
        public void NamedOperandsCompileToStableBindingsWithExplicitValueTypes()
        {
            var code = AbilityProgramCompiler.Compile("PushInt 3\nStoreKeyed Ledger PerAlly Integer\nLoadMemory Local Temporary Turn\nEnd", new());
            Assert.That(unchecked((uint)code[1].A), Is.EqualTo(StableHash32.HashFromString("PerAlly")));
            Assert.That(unchecked((uint)code[1].B), Is.EqualTo(StableHash32.HashFromString("Ledger")));
            Assert.That(code[1].C, Is.EqualTo((int)GameplayValueType.Integer));
            Assert.That(code[2].B, Is.EqualTo(0));
            Assert.That(code[2].C, Is.EqualTo((int)GameplayValueType.Turn));
        }

        [TestCase("LoadMemory Local Count")]
        [TestCase("LoadMemory Instance Count 255")]
        [TestCase("LoadKeyed Local Count Integer")]
        [TestCase("PushRef Unknown")]
        [TestCase("Heal")]
        public void InvalidNamedInstructionsAreRejected(string source)
        {
            Assert.That(() => AbilityProgramCompiler.Compile(source, new()), Throws.TypeOf<FormatException>());
        }

        [TestCase("StoreMemory Instance Count Integer")]
        [TestCase("RemoveKey Instance Count Integer")]
        [TestCase("ResetMemory Local Count Integer")]
        [TestCase("ClearKeys Instance Count Integer")]
        [TestCase("Revive Flat")]
        public void InterceptionRejectsMemoryAndLifecycleWrites(string mutation)
        {
            List<InstructionDefinition> code = AbilityProgramCompiler.Compile(mutation + "\nTryInterrupt", new());
            Assert.That(() => AbilityProgramCompiler.ValidateTrigger(BattleEventType.DamageRequested,
                BattleEventPhase.Interception, code, "candidate"), Throws.TypeOf<FormatException>());
        }
    }
}
