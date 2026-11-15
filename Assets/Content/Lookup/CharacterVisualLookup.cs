using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace Archeus.Battle.Presentation.Assets
{
    [CreateAssetMenu(
        fileName = "CharacterVisualLookup",
        menuName = "Archeus/Lookup/Character Visual Lookup"
    )]
    public sealed class CharacterVisualLookup : ScriptableObject
    {
        [Serializable]
        private sealed class Entry
        {
            [SerializeField]
            private CharacterDefinition definition;

            [SerializeField]
            private AssetReferenceGameObject prefab;

            public CharacterDefinition Definition => definition;
            public AssetReferenceGameObject Prefab => prefab;
        }

        [SerializeField]
        private List<Entry> entries = new();

        private Dictionary<uint, AssetReferenceGameObject> prefabLookup;

        public bool TryInitialise(out string error)
        {
            if (prefabLookup != null)
            {
                error = null;
                return true;
            }

            if (entries == null || entries.Count == 0)
            {
                error = "Character visual catalogue is empty.";
                return false;
            }

            var lookup = new Dictionary<uint, AssetReferenceGameObject>();

            foreach (Entry entry in entries)
            {
                if (entry == null || entry.Definition == null)
                {
                    error = "Catalogue contains a missing character definition.";
                    return false;
                }

                string characterID = entry.Definition.ID;

                if (string.IsNullOrWhiteSpace(characterID))
                {
                    error = $"Character '{entry.Definition.name}' has no valid ID.";
                    return false;
                }

                if (entry.Prefab == null || !entry.Prefab.RuntimeKeyIsValid())
                {
                    error = $"Character '{characterID}' has no valid prefab reference.";
                    return false;
                }

                uint definitionID = StableHash32.HashFromString(characterID);

                if (!lookup.TryAdd(definitionID, entry.Prefab))
                {
                    error =
                        $"Duplicate or colliding character definition ID: "
                        + $"'{characterID}' (Hash={definitionID}).";

                    return false;
                }
            }

            prefabLookup = lookup;
            error = null;

            return true;
        }

        public bool TryGetPrefab(uint definitionID, out AssetReferenceGameObject prefab)
        {
            if (!TryInitialise(out string error))
            {
                throw new InvalidOperationException(error);
            }

            return prefabLookup.TryGetValue(definitionID, out prefab);
        }

        private void OnEnable()
        {
            prefabLookup = null;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            prefabLookup = null;
        }
#endif
    }
}
