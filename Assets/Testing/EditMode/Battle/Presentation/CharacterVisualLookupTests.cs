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
    /// Tests the shipped catalogue API without changing its production visibility.
    /// Entries are private serialized authoring data, so only this fixture helper uses reflection.
    /// </summary>
    public sealed class CharacterVisualLookupTests
    {
        private CharacterVisualLookup lookup;
        private readonly List<CharacterDefinition> definitions = new();

        private static readonly Type EntryType = typeof(CharacterVisualLookup).GetNestedType(
            "Entry",
            BindingFlags.NonPublic
        );
        private static readonly FieldInfo EntriesField = typeof(CharacterVisualLookup).GetField(
            "entries",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        private static readonly FieldInfo DefinitionField = EntryType?.GetField(
            "definition",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        private static readonly FieldInfo PrefabField = EntryType?.GetField(
            "prefab",
            BindingFlags.Instance | BindingFlags.NonPublic
        );

        [SetUp]
        public void SetUp()
        {
            Assert.That(EntryType, Is.Not.Null);
            Assert.That(EntriesField, Is.Not.Null);
            Assert.That(DefinitionField, Is.Not.Null);
            Assert.That(PrefabField, Is.Not.Null);
            lookup = ScriptableObject.CreateInstance<CharacterVisualLookup>();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (CharacterDefinition definition in definitions)
                if (definition != null)
                    UnityEngine.Object.DestroyImmediate(definition);
            definitions.Clear();
            if (lookup != null)
                UnityEngine.Object.DestroyImmediate(lookup);
        }

        private CharacterDefinition Character(string id)
        {
            var definition = ScriptableObject.CreateInstance<CharacterDefinition>();
            definition.ID = id;
            definitions.Add(definition);
            return definition;
        }

        private static AssetReferenceGameObject Prefab(string guid = null)
        {
            return new AssetReferenceGameObject(guid ?? Guid.NewGuid().ToString("N"));
        }

        private void SetEntries(
            params (CharacterDefinition Definition, AssetReferenceGameObject Prefab)[] entries
        )
        {
            IList list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(EntryType));

            foreach (var entry in entries)
            {
                object serializedEntry = Activator.CreateInstance(EntryType, true);
                DefinitionField.SetValue(serializedEntry, entry.Definition);
                PrefabField.SetValue(serializedEntry, entry.Prefab);
                list.Add(serializedEntry);
            }

            EntriesField.SetValue(lookup, list);
            // Simulates an Inspector edit, which invalidates the cached dictionary.
            typeof(CharacterVisualLookup)
                .GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(lookup, null);
        }

        [Test]
        public void EmptyCatalogue_RejectsInitialisation()
        {
            Assert.That(lookup.TryInitialise(out string error), Is.False);
            StringAssert.Contains("empty", error);
        }

        [Test]
        public void MissingDefinition_RejectsInitialisation()
        {
            SetEntries((null, Prefab()));
            Assert.That(lookup.TryInitialise(out string error), Is.False);
            StringAssert.Contains("missing character definition", error);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        public void MissingOrWhitespaceCharacterID_RejectsInitialisation(string id)
        {
            SetEntries((Character(id), Prefab()));
            Assert.That(lookup.TryInitialise(out string error), Is.False);
            StringAssert.Contains("no valid ID", error);
        }

        [Test]
        public void MissingPrefab_RejectsInitialisation()
        {
            SetEntries((Character("C1"), null));
            Assert.That(lookup.TryInitialise(out string error), Is.False);
            StringAssert.Contains("no valid prefab reference", error);
        }

        [Test]
        public void EmptyGuid_RejectsInitialisation()
        {
            SetEntries((Character("C1"), Prefab("")));
            Assert.That(lookup.TryInitialise(out string error), Is.False);
            StringAssert.Contains("no valid prefab reference", error);
        }

        [Test]
        public void DuplicateDefinitionIDs_RejectsInitialisationEvenWithDifferentPrefabs()
        {
            SetEntries((Character("C1"), Prefab()), (Character("C1"), Prefab()));
            Assert.That(lookup.TryInitialise(out string error), Is.False);
            StringAssert.Contains("Duplicate or colliding", error);
        }

        [Test]
        public void DistinctDefinitions_ResolveToTheirOwnReferences()
        {
            var first = Prefab();
            var second = Prefab();
            SetEntries((Character("C1"), first), (Character("C2"), second));

            Assert.That(lookup.TryInitialise(out string error), Is.True, error);
            Assert.That(lookup.TryGetPrefab(StableHash32.HashFromString("C1"), out var a), Is.True);
            Assert.That(lookup.TryGetPrefab(StableHash32.HashFromString("C2"), out var b), Is.True);
            Assert.That(a, Is.SameAs(first));
            Assert.That(b, Is.SameAs(second));
        }

        [Test]
        public void TwoDefinitionsSharingTheSamePrefabReference_AreValid()
        {
            var shared = Prefab();
            SetEntries((Character("C1"), shared), (Character("C2"), shared));

            Assert.That(lookup.TryInitialise(out string error), Is.True, error);
            Assert.That(lookup.TryGetPrefab(StableHash32.HashFromString("C1"), out var a), Is.True);
            Assert.That(lookup.TryGetPrefab(StableHash32.HashFromString("C2"), out var b), Is.True);
            Assert.That(a.AssetGUID, Is.EqualTo(b.AssetGUID));
        }

        [Test]
        public void UnknownDefinition_ReturnsFalseAndNull()
        {
            SetEntries((Character("C1"), Prefab()));
            Assert.That(
                lookup.TryGetPrefab(StableHash32.HashFromString("Unknown"), out var missing),
                Is.False
            );
            Assert.That(missing, Is.Null);
        }

        [Test]
        public void Lookup_InitialisesLazilyAndRemainsIdempotent()
        {
            var reference = Prefab();
            SetEntries((Character("C1"), reference));
            Assert.That(
                lookup.TryGetPrefab(StableHash32.HashFromString("C1"), out var result),
                Is.True
            );
            Assert.That(result, Is.SameAs(reference));
            Assert.That(lookup.TryInitialise(out string error), Is.True, error);
        }

        [Test]
        public void InvalidCatalogue_LookupThrowsInsteadOfSilentlyReturningMissing()
        {
            Assert.Throws<InvalidOperationException>(() =>
                lookup.TryGetPrefab(StableHash32.HashFromString("C1"), out _)
            );
        }

        [Test]
        public void InitialisationFailure_DoesNotPoisonFutureValidInitialisation()
        {
            SetEntries((Character("C1"), null));
            Assert.That(lookup.TryInitialise(out _), Is.False);
            SetEntries((Character("C1"), Prefab()));
            Assert.That(lookup.TryInitialise(out string error), Is.True, error);
        }

        [Test]
        public void OnValidate_InvalidatesPreviouslyCachedLookup()
        {
            var oldPrefab = Prefab();
            var newPrefab = Prefab();
            SetEntries((Character("C1"), oldPrefab));
            Assert.That(lookup.TryInitialise(out _), Is.True);
            SetEntries((Character("C1"), newPrefab));
            Assert.That(
                lookup.TryGetPrefab(StableHash32.HashFromString("C1"), out var found),
                Is.True
            );
            Assert.That(found.AssetGUID, Is.EqualTo(newPrefab.AssetGUID));
        }
    }
}
