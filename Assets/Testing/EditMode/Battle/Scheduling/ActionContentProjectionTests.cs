using System.Collections.Generic;
using System.Linq;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Scheduling;
using Archeus.Content.Blobs;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Testing.Battle.Scheduling
{
    public sealed class ActionContentProjectionTests
    {
        [Test]
        public void ReferencedProgramIsCollectedAndBakedIntoCharacterBinding()
        {
            var character = ScriptableObject.CreateInstance<CharacterDefinition>();
            var action = ScriptableObject.CreateInstance<CharacterActionDefinition>();
            var program = ScriptableObject.CreateInstance<AbilityProgramDefinition>();
            try
            {
                character.ID = "C_Test";
                action.ID = "C_Test_Normal";
                action.ActionType = CharacterActionType.NormalAttack;
                action.TargetMode = ActionTargetMode.AllEnemies;
                action.Program = program;
                program.ID = "Test_Program";
                character.Actions.Add(action);
                var programs = new List<AbilityProgramDefinition>();
                CharacterActionBaking.CollectPrograms(new List<CharacterDefinition> { character }, programs);
                Assert.That(programs, Is.EqualTo(new[] { program }));
                using var builder = new BlobBuilder(Allocator.Temp);
                ref var blob = ref builder.ConstructRoot<CharacterDefinitionBlob>();
                var map = new Dictionary<uint, int> { [StableHash32.HashFromString(program.ID)] = 0 };
                CharacterActionBaking.WriteBindings(ref blob.Actions, character, builder, map);
                using var baked = builder.CreateBlobAssetReference<CharacterDefinitionBlob>(Allocator.Persistent);
                var binding = baked.Value.Actions[0];
                Assert.That(binding.DefinitionID, Is.EqualTo(action.DefinitionID));
                Assert.That(binding.ProgramIndex, Is.Zero);
                Assert.That(binding.TargetMode, Is.EqualTo(ActionTargetMode.AllEnemies));
            }
            finally
            {
                Object.DestroyImmediate(character);
                Object.DestroyImmediate(action);
                Object.DestroyImmediate(program);
            }
        }

        [Test]
        public void AuthoredAoEOfferUsesRuntimeBindingAndRejectsLegacyFallback()
        {
            using var f = new SchedulerTestFixture(false);
            f.EM.AddBuffer<ActionProgramBinding>(f.Mei).Add(new ActionProgramBinding
            {
                Type = CharacterActionType.NormalAttack,
                DefinitionID = 9,
                ProgramIndex = 3,
                TargetMode = ActionTargetMode.AllEnemies,
            });
            uint actor = ActionOrderPublication.RuntimeID(f.EM, f.Mei);
            var offer = f.Projection.Offers.Single(x => x.SourceRuntimeID == actor
                && x.ActionType == CharacterActionType.NormalAttack);
            Assert.That(offer.DefinitionID, Is.EqualTo(9u));
            Assert.That(offer.TargetMode, Is.EqualTo(ActionTargetMode.AllEnemies));
            Assert.That(offer.Enabled, Is.True);
            Assert.That(ActionQueueService.Definition(f.EM, new PlannedAction
            {
                Source = f.Mei,
                CharacterAction = CharacterActionType.NormalAttack,
                DefinitionID = 0,
            }, out _), Is.False);
            f.Plan(f.Mei, Entity.Null, definitionID: 9);
            Assert.That(f.Projection.Contexts.Single().Pending[0].TargetMode,
                Is.EqualTo(ActionTargetMode.AllEnemies));
        }

        [Test]
        public void ReadOnlyOfferProjectionRespectsPendingSingleEnemyRestriction()
        {
            using var f = new SchedulerTestFixture(false);
            uint actor = ActionOrderPublication.RuntimeID(f.EM, f.Mei);
            uint target = ActionOrderPublication.RuntimeID(f.EM, f.Enemy);
            var before = f.Projection;
            var offer = before.Offers.Single(x => x.SourceRuntimeID == actor
                && x.ActionType == CharacterActionType.NormalAttack);
            Assert.That(offer.AllowsTarget(target), Is.True);
            Assert.That(before.Contexts.Single().Pending.Length, Is.Zero);
            uint queueID = f.Plan(f.Mei, f.Enemy);
            var after = f.Projection;
            offer = after.Offers.Single(x => x.SourceRuntimeID == actor
                && x.ActionType == CharacterActionType.NormalAttack);
            Assert.That(offer.AllowsTarget(target), Is.False);
            Assert.That(after.Contexts.Single().RemainingAP,
                Is.EqualTo(before.Contexts.Single().RemainingAP - 1));
            Assert.That(ActionQueueService.TryRemove(f.EM, f.Battle, f.Context, queueID, true), Is.True);
            Assert.That(f.Projection.Offers.Single(x => x.SourceRuntimeID == actor
                && x.ActionType == CharacterActionType.NormalAttack).AllowsTarget(target), Is.True);
        }
    }
}
