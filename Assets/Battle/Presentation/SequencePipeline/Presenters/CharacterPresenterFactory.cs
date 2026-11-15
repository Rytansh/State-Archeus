using System;
using System.Collections.Generic;
using Archeus.Battle.Presentation.Assets;
using Archeus.Battle.Presentation.Presenters;
using UnityEngine;

namespace Archeus.Battle.Presentation
{
    /// <summary>
    /// Owns character GameObject instances for one battle. The asset session
    /// owns their loaded Addressables assets; this class owns their instances.
    /// </summary>
    public sealed class CharacterPresenterFactory
    {
        private sealed class Instance
        {
            public uint DefinitionID;
            public GameObject Root;
            public CharacterPresenter Presenter;
        }

        private readonly BattleAssetLoadSession assets;
        private readonly PresentationRegistry registry;
        private readonly Transform parent;
        private readonly Dictionary<uint, Instance> instances = new();

        public CharacterPresenterFactory(
            BattleAssetLoadSession assets,
            PresentationRegistry registry,
            Transform parent
        )
        {
            this.assets = assets ?? throw new ArgumentNullException(nameof(assets));
            this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
            this.parent = parent;
        }

        public bool TryGetOrCreate(
            uint runtimeID,
            uint definitionID,
            out GameObject instanceRoot,
            out string error
        )
        {
            instanceRoot = null;
            error = null;

            if (instances.TryGetValue(runtimeID, out Instance existing))
            {
                if (existing.DefinitionID != definitionID || existing.Root == null)
                {
                    error = $"Runtime ID {runtimeID} was reused or its presenter was destroyed.";
                    return false;
                }
                instanceRoot = existing.Root;
                return true;
            }

            if (!assets.TryGetLoadedPrefab(definitionID, out GameObject prefab))
            {
                error = $"No loaded prefab for definition {definitionID}.";
                return false;
            }

            // For this MVP we require the presenter on the prefab ROOT.
            // BattleFieldSlotPresenter activates the presenter's GameObject;
            // that must be the same GameObject as the instantiated root.
            if (prefab.GetComponent<CharacterPresenter>() == null)
            {
                error = $"Prefab '{prefab.name}' needs CharacterPresenter on its root.";
                return false;
            }

            GameObject root = null;
            CharacterPresenter presenter = null;
            try
            {
                root = UnityEngine.Object.Instantiate(prefab, parent);
                presenter = root.GetComponent<CharacterPresenter>();
                presenter.Initialise(runtimeID);

                if (!registry.Register(presenter))
                {
                    error = $"Runtime ID {runtimeID} is already registered.";
                    UnityEngine.Object.Destroy(root);
                    return false;
                }

                root.SetActive(false);
                instances.Add(
                    runtimeID,
                    new Instance
                    {
                        DefinitionID = definitionID,
                        Root = root,
                        Presenter = presenter,
                    }
                );
                instanceRoot = root;
                return true;
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(presenter, null))
                    registry.Unregister(runtimeID, presenter);
                if (root != null)
                    UnityEngine.Object.Destroy(root);
                error = $"Could not instantiate character {runtimeID}: {ex.Message}";
                return false;
            }
        }

        public bool TryGetPresenter(uint runtimeID, out CharacterPresenter presenter)
        {
            presenter = null;
            if (
                !instances.TryGetValue(runtimeID, out Instance instance)
                || instance.Root == null
                || instance.Presenter == null
            )
                return false;

            presenter = instance.Presenter;
            return true;
        }

        public void HideExcept(ISet<uint> fieldedRuntimeIDs)
        {
            foreach (var pair in instances)
            {
                GameObject root = pair.Value.Root;
                if (root == null)
                    continue;
                bool active = fieldedRuntimeIDs.Contains(pair.Key);
                if (root.activeSelf != active)
                    root.SetActive(active);
            }
        }

        public void DestroyInstances()
        {
            foreach (var pair in instances)
            {
                Instance instance = pair.Value;
                registry.Unregister(pair.Key, instance.Presenter);
                if (instance.Root != null)
                    UnityEngine.Object.Destroy(instance.Root);
            }
            instances.Clear();
        }
    }
}
