using System;
using System.Collections;
using System.Reflection;
using Archeus.Battle.Presentation.Assets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Archeus.Testing.Battle.Presentation.Assets
{
    /// <summary>
    /// Real Addressables PlayMode tests. Requires the generated test fixture asset.
    /// Run Tools > Archeus > Tests > Create Battle Asset Fixtures once before testing.
    /// For Editor PlayMode select Addressables > Groups > Play Mode Script >
    /// Use Asset Database (fastest). Also run a separate content-build smoke test later.
    /// </summary>
    public sealed class BattleAssetLoadSessionPlaymodeTests
    {
        private const string FixtureResourceName = "ArcheusBattleAssetTestLookup";
        private static readonly uint C1 = StableHash32.HashFromString("C1");
        private static readonly uint C2 = StableHash32.HashFromString("C2");
        private static readonly uint C3 = StableHash32.HashFromString("C3");
        private static readonly uint C4 = StableHash32.HashFromString("C4");

        private CharacterVisualLookup lookup;

        [SetUp]
        public void SetUp()
        {
            lookup = Resources.Load<CharacterVisualLookup>(FixtureResourceName);
            Assert.That(
                lookup,
                Is.Not.Null,
                "Missing generated fixture. In the Unity Editor run "
                    + "Tools > Archeus > Tests > Create Battle Asset Fixtures. "
                    + "Then use Addressables Play Mode Script: Use Asset Database (fastest)."
            );
            Assert.That(lookup.TryInitialise(out string error), Is.True, error);
        }

        private static IEnumerator AwaitFinish(BattleAssetLoadSession session)
        {
            const int maxFrames = 600;
            for (int frame = 0; frame < maxFrames; frame++)
            {
                session.Poll();
                if (session.State != BattleAssetLoadState.Loading)
                    yield break;
                yield return null;
            }
            Assert.Fail(
                $"Addressables load timed out after {maxFrames} frames. State={session.State}."
            );
        }

        [UnityTest]
        public IEnumerator SingleDefinition_LoadsPrefabWithoutInstantiatingIt()
        {
            using var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1 });
            yield return AwaitFinish(session);

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
            Assert.That(session.Error, Is.Null);
            Assert.That(session.TryGetLoadedPrefab(C1, out GameObject prefab), Is.True);
            Assert.That(prefab, Is.Not.Null);
            // A prefab asset is not a live GameObject in a loaded scene.
            Assert.That(prefab.scene.IsValid(), Is.False);
            Assert.That(OperationCount(session), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator TwoDefinitionsSharingOnePrefab_LoadOnlyOneAssetOperation()
        {
            using var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1, C2 });
            yield return AwaitFinish(session);

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
            Assert.That(session.TryGetLoadedPrefab(C1, out var first), Is.True);
            Assert.That(session.TryGetLoadedPrefab(C2, out var second), Is.True);
            Assert.That(first, Is.SameAs(second));
            Assert.That(
                OperationCount(session),
                Is.EqualTo(1),
                "Both definitions share the same AssetGUID; the session should start one load."
            );
        }

        [UnityTest]
        public IEnumerator DuplicateRequestedDefinitionIDs_DoNotCauseDuplicateLoads()
        {
            using var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1, C1, C2, C2, C1 });
            yield return AwaitFinish(session);

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
            Assert.That(OperationCount(session), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator TwoDifferentPrefabs_AreLoadedIndependently()
        {
            using var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1, C3 });
            yield return AwaitFinish(session);

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
            Assert.That(session.TryGetLoadedPrefab(C1, out var first), Is.True);
            Assert.That(session.TryGetLoadedPrefab(C3, out var third), Is.True);
            Assert.That(first, Is.Not.SameAs(third));
            Assert.That(OperationCount(session), Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator UnknownDefinitionAfterSuccessfulLoading_ReturnsFalse()
        {
            using var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1 });
            yield return AwaitFinish(session);

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
            Assert.That(
                session.TryGetLoadedPrefab(C3, out var missing),
                Is.False,
                "C3 is in the catalogue but was not requested by this particular session."
            );
            Assert.That(missing, Is.Null);
        }

        [UnityTest]
        public IEnumerator BeginLoadTwice_ThrowsEvenIfFirstLoadCompleted()
        {
            using var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1 });
            Assert.Throws<InvalidOperationException>(() => session.BeginLoad(new[] { C2 }));
            yield return AwaitFinish(session);
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
            Assert.Throws<InvalidOperationException>(() => session.BeginLoad(new[] { C2 }));
        }

        [UnityTest]
        public IEnumerator DisposeAfterReady_MakesPrefabsUnavailableAndIsIdempotent()
        {
            var session = new BattleAssetLoadSession(lookup);
            try
            {
                session.BeginLoad(new[] { C1 });
                yield return AwaitFinish(session);
                Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);

                session.Dispose();
                session.Dispose();
                Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Released));
                Assert.That(OperationCount(session), Is.Zero);
                Assert.That(session.TryGetLoadedPrefab(C1, out var prefab), Is.False);
                Assert.That(prefab, Is.Null);
                Assert.Throws<InvalidOperationException>(() => session.BeginLoad(new[] { C1 }));
            }
            finally
            {
                session.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator DisposeImmediatelyAfterStarting_CancelsSessionWithoutLaterResurrection()
        {
            var session = new BattleAssetLoadSession(lookup);
            session.BeginLoad(new[] { C1, C3 });
            session.Dispose();

            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Released));
            Assert.That(OperationCount(session), Is.Zero);
            for (int i = 0; i < 5; i++)
                yield return null;
            session.Poll();
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Released));
            Assert.That(session.TryGetLoadedPrefab(C1, out _), Is.False);
        }

        [UnityTest]
        public IEnumerator IndependentSessions_OneDisposingDoesNotInvalidateTheOther()
        {
            var first = new BattleAssetLoadSession(lookup);
            var second = new BattleAssetLoadSession(lookup);
            try
            {
                first.BeginLoad(new[] { C1 });
                second.BeginLoad(new[] { C1 });
                yield return AwaitFinish(first);
                yield return AwaitFinish(second);
                Assert.That(first.State, Is.EqualTo(BattleAssetLoadState.Ready), first.Error);
                Assert.That(second.State, Is.EqualTo(BattleAssetLoadState.Ready), second.Error);

                first.Dispose();
                Assert.That(second.TryGetLoadedPrefab(C1, out GameObject prefab), Is.True);
                Assert.That(prefab, Is.Not.Null);
                Assert.That(second.State, Is.EqualTo(BattleAssetLoadState.Ready));
            }
            finally
            {
                first.Dispose();
                second.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator MissingAddressableAsset_FailsAndReleasesAnyStartedOperations()
        {
            // C4 resolves in the visual catalogue, but deliberately points at
            // a GUID that isn't in the Addressables catalog. This exercises an
            // actual load failure, not just a missing visual definition.
            using var session = new BattleAssetLoadSession(lookup);
            bool previousIgnore = LogAssert.ignoreFailingMessages;
            try
            {
                // Addressables can log its own InvalidKeyException before the
                // session reports Failed. This test explicitly expects failure.
                LogAssert.ignoreFailingMessages = true;
                session.BeginLoad(new[] { C1, C4 });
                yield return AwaitFinish(session);

                Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Failed));
                StringAssert.Contains("Failed to load character asset", session.Error);
                Assert.That(
                    OperationCount(session),
                    Is.Zero,
                    "Failure should release both successful and failed load handles."
                );
                Assert.That(session.TryGetLoadedPrefab(C1, out _), Is.False);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = previousIgnore;
            }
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
