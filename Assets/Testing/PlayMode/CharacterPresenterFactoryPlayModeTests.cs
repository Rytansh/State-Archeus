using System.Collections;
using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Assets;
using Archeus.Battle.Presentation.Presenters;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class CharacterPresenterFactoryPlayModeTests
    {
        private static readonly uint C1 = StableHash32.HashFromString("C1");
        private static readonly uint C2 = StableHash32.HashFromString("C2");
        private static readonly uint C5 = StableHash32.HashFromString("C5");

        private static IEnumerator Load(BattleAssetLoadSession session)
        {
            for (int frame = 0; frame < 600 && session.State == BattleAssetLoadState.Loading; frame++)
            { session.Poll(); yield return null; }
            Assert.That(session.State, Is.EqualTo(BattleAssetLoadState.Ready), session.Error);
        }

        [UnityTest]
        public IEnumerator SameDefinitionCreatesSeparateRuntimePresentersButCachesEachInstance()
        {
            var lookup = Resources.Load<CharacterVisualLookup>("ArcheusBattleAssetTestLookup");
            Assert.That(lookup, Is.Not.Null, "Generate the Addressables test fixtures first.");
            var session = new BattleAssetLoadSession(lookup);
            var registry = new PresentationRegistry();
            var root = new GameObject("Factory test instances");
            var factory = new CharacterPresenterFactory(session, registry, root.transform);
            try
            {
                session.BeginLoad(new[] { C1, C2 });
                yield return Load(session);

                Assert.That(factory.TryGetOrCreate(100, C1, out GameObject first, out string error), Is.True, error);
                Assert.That(factory.TryGetOrCreate(101, C2, out GameObject second, out error), Is.True, error);
                Assert.That(first, Is.Not.SameAs(second));
                Assert.That(first.activeSelf, Is.False);
                Assert.That(second.activeSelf, Is.False);
                Assert.That(first.GetComponent<CharacterPresenter>().RuntimeID, Is.EqualTo(100));
                Assert.That(second.GetComponent<CharacterPresenter>().RuntimeID, Is.EqualTo(101));
                Assert.That(registry.TryGet(100, out var firstPresenter), Is.True);
                Assert.That(registry.TryGet(101, out var secondPresenter), Is.True);
                Assert.That(factory.TryGetOrCreate(100, C1, out GameObject reused, out error), Is.True, error);
                Assert.That(reused, Is.SameAs(first));
                Assert.That(root.transform.childCount, Is.EqualTo(2));
                Assert.That(factory.TryGetOrCreate(100, C2, out _, out error), Is.False);
                StringAssert.Contains("reused", error);
                Assert.That(factory.TryGetPresenter(100, out _), Is.True);
                Assert.That(factory.TryGetPresenter(999, out _), Is.False);

                factory.HideExcept(new System.Collections.Generic.HashSet<uint> { 101 });
                Assert.That(first.activeSelf, Is.False);
                Assert.That(second.activeSelf, Is.True);
            }
            finally
            {
                factory.DestroyInstances();
            }
            yield return null; // Unity Destroy() completion before Addressables release.
            Assert.That(registry.TryGet(100, out _), Is.False);
            Assert.That(registry.TryGet(101, out _), Is.False);
            session.Dispose();
            Object.Destroy(root);
        }

        [UnityTest]
        public IEnumerator PrefabWithoutRootCharacterPresenterIsRejectedWithoutRegistration()
        {
            var lookup = Resources.Load<CharacterVisualLookup>("ArcheusBattleAssetTestLookup");
            Assert.That(lookup, Is.Not.Null);
            var session = new BattleAssetLoadSession(lookup);
            var registry = new PresentationRegistry();
            var root = new GameObject("Broken factory test");
            var factory = new CharacterPresenterFactory(session, registry, root.transform);
            session.BeginLoad(new[] { C5 });
            yield return Load(session);
            Assert.That(factory.TryGetOrCreate(501, C5, out _, out string error), Is.False);
            StringAssert.Contains("on its root", error);
            Assert.That(registry.TryGet(501, out _), Is.False);
            Assert.That(root.transform.childCount, Is.Zero);
            factory.DestroyInstances();
            yield return null;
            session.Dispose();
            Object.Destroy(root);
        }

        [UnityTest]
        public IEnumerator RegisteredRuntimeCollisionFailsWithoutStealingOriginalPresenter()
        {
            var lookup = Resources.Load<CharacterVisualLookup>("ArcheusBattleAssetTestLookup");
            Assert.That(lookup, Is.Not.Null);
            var session = new BattleAssetLoadSession(lookup);
            var registry = new PresentationRegistry();
            var parent = new GameObject("Collision factory test");
            var originalGO = new GameObject("Already registered");
            var original = originalGO.AddComponent<CharacterPresenter>();
            original.Initialise(600);
            Assert.That(registry.Register(original), Is.True);
            var factory = new CharacterPresenterFactory(session, registry, parent.transform);
            session.BeginLoad(new[] { C1 });
            yield return Load(session);
            Assert.That(factory.TryGetOrCreate(600, C1, out _, out string error), Is.False);
            StringAssert.Contains("already registered", error);
            Assert.That(registry.TryGet(600, out var stillRegistered), Is.True);
            Assert.That(stillRegistered, Is.SameAs(original));
            factory.DestroyInstances();
            yield return null; // failed instantiation is destroyed at end of frame
            Assert.That(parent.transform.childCount, Is.Zero);
            session.Dispose();
            registry.Unregister(original);
            Object.Destroy(originalGO);
            Object.Destroy(parent);
        }
    }
}
