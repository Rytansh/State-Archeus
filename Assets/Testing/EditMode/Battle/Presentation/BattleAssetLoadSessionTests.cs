using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Archeus.Battle.Presentation.Assets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace Archeus.Testing.Battle.Presentation.Assets
{
    /// <summary>
    /// Synchronous validation and state-transition tests. These don't need an
    /// Addressables content build or any scene/prefab fixtures.
    /// </summary>
    public sealed class BattleAssetLoadSessionTests
    {
        private readonly List<UnityEngine.Object> objects = new();

        private CharacterVisualLookup LookupWith(string id, string guid = null)
        {
            var definition = ScriptableObject.CreateInstance<CharacterDefinition>();
            definition.ID = id;
            objects.Add(definition);

            var lookup = ScriptableObject.CreateInstance<CharacterVisualLookup>();
            objects.Add(lookup);

            Type entryType = typeof(CharacterVisualLookup).GetNestedType(
                "Entry",
                BindingFlags.NonPublic
            );
            Assert.That(entryType, Is.Not.Null);
            object entry = Activator.CreateInstance(entryType, true);
            entryType
                .GetField("definition", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(entry, definition);
            entryType
                .GetField("prefab", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(
                    entry,
                    new AssetReferenceGameObject(guid ?? Guid.NewGuid().ToString("N"))
                );

            var entries = (IList)
                Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));
            entries.Add(entry);
            typeof(CharacterVisualLookup)
                .GetField("entries", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(lookup, entries);
            return lookup;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in objects)
                if (obj != null)
                    UnityEngine.Object.DestroyImmediate(obj);
            objects.Clear();
        }

        [Test]
        public void NullCatalogue_IsRejectedImmediately()
        {
            Assert.Throws<ArgumentNullException>(() => new BattleAssetLoadSession(null));
        }

        [Test]
        public void NewSession_StartsUnstartedWithNoError()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.NotStarted));
            Assert.That(session.Error, Is.Null);
            session.Poll();
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.NotStarted));
        }

        [Test]
        public void NullInput_TransitionsToFailedWithoutThrowing()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            Assert.DoesNotThrow(() => session.BeginLoad(null));
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
            StringAssert.Contains("characterDefinitionIDs", session.Error);
        }

        [Test]
        public void EmptyInput_TransitionsToFailed()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.BeginLoad(Array.Empty<uint>());
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
            StringAssert.Contains("No character assets", session.Error);
        }

        [Test]
        public void MissingDefinition_TransitionsToFailed()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.BeginLoad(new[] { StableHash32.HashFromString("C2") });
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
            StringAssert.Contains("Missing character visual", session.Error);
            Assert.That(
                session.TryGetLoadedPrefab(StableHash32.HashFromString("C2"), out var prefab),
                Is.False
            );
            Assert.That(prefab, Is.Null);
        }

        [Test]
        public void MixedKnownAndUnknownDefinitions_FailBeforeStartingAnyLoads()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.BeginLoad(
                new[] { StableHash32.HashFromString("C1"), StableHash32.HashFromString("C2") }
            );

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
            // No asynchronous operation should be started before ALL IDs resolve.
            Assert.That(OperationCount(session), Is.Zero);
        }

        [Test]
        public void InvalidCatalogue_TransitionsToFailed()
        {
            var empty = ScriptableObject.CreateInstance<CharacterVisualLookup>();
            objects.Add(empty);
            using var session = new BattleAssetLoadSession(empty);
            session.BeginLoad(new[] { StableHash32.HashFromString("C1") });
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
            StringAssert.Contains("empty", session.Error);
        }

        [Test]
        public void LookupBeforeLoad_ReturnsFalse()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            Assert.That(
                session.TryGetLoadedPrefab(StableHash32.HashFromString("C1"), out var prefab),
                Is.False
            );
            Assert.That(prefab, Is.Null);
        }

        [Test]
        public void RepeatBeginLoadAfterFailure_Throws()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.BeginLoad(Array.Empty<uint>());
            Assert.Throws<InvalidOperationException>(() =>
                session.BeginLoad(new[] { StableHash32.HashFromString("C1") })
            );
        }

        [Test]
        public void PollAfterFailure_DoesNotChangeFailureOrError()
        {
            using var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.BeginLoad(Array.Empty<uint>());
            string error = session.Error;
            session.Poll();
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
            Assert.That(session.Error, Is.EqualTo(error));
        }

        [Test]
        public void DisposeBeforeLoad_IsIdempotentAndPreventsReuse()
        {
            var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.Dispose();
            session.Dispose();
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Released));
            Assert.Throws<InvalidOperationException>(() =>
                session.BeginLoad(new[] { StableHash32.HashFromString("C1") })
            );
            Assert.That(
                session.TryGetLoadedPrefab(StableHash32.HashFromString("C1"), out _),
                Is.False
            );
        }

        [Test]
        public void DisposeAfterFailure_ReleasesAndClearsSessionState()
        {
            var session = new BattleAssetLoadSession(LookupWith("C1"));
            session.BeginLoad(Array.Empty<uint>());
            session.Dispose();
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Released));
            Assert.That(OperationCount(session), Is.Zero);
        }

        private static int OperationCount(BattleAssetLoadSession session)
        {
            FieldInfo field = typeof(BattleAssetLoadSession).GetField(
                "operations",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            Assert.That(field, Is.Not.Null);
            return ((IDictionary)field.GetValue(session)).Count;
        }
    }
}
