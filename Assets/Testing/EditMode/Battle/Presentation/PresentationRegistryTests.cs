using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Presenters;
using NUnit.Framework;
using UnityEngine;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class PresentationRegistryTests
    {
        [Test]
        public void IdentityRegistrationUnregistrationAndDestroyedComponentAreSafe()
        {
            var registry = new PresentationRegistry();
            var go = new GameObject("Registered character");
            var presenter = go.AddComponent<CharacterPresenter>();
            presenter.Initialise(10);
            try
            {
                Assert.That(registry.Register(presenter), Is.True);
                Assert.That(registry.Register(presenter), Is.False);
                Assert.That(registry.TryGet(10, out var resolved), Is.True);
                Assert.That(resolved, Is.SameAs(presenter));
                registry.Unregister(999, presenter);
                Assert.That(registry.TryGet(10, out _), Is.True);
                registry.Unregister(10, presenter);
                Assert.That(registry.TryGet(10, out _), Is.False);
                Assert.That(registry.Register(presenter), Is.True);
            }
            finally { Object.DestroyImmediate(go); }
            Assert.That(registry.TryGet(10, out _), Is.False,
                "Destroyed Unity objects should not remain accessible through registry lookups.");
        }
    }
}
