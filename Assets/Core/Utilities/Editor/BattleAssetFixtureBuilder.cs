#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Archeus.Battle.Presentation.Assets;
using Archeus.Battle.Presentation.Presenters;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace Archeus.Testing.Editor
{
    /// <summary>
    /// One-time creator of persistent, tiny test fixtures. These are ordinary
    /// project assets so PlayMode tests never modify the asset database mid-run.
    /// Safe to run again: it reuses existing GUIDs.
    /// </summary>
    public static class BattleAssetFixtureBuilder
    {
        private const string Root = "Assets/Testing/AssetFixtures/BattleAssets";
        private const string ResourcesFolder = "Assets/Testing/PlayMode/Resources";
        private const string LookupPath = ResourcesFolder + "/ArcheusBattleAssetTestLookup.asset";

        [MenuItem("Archeus/Testing/Create Battle Asset Fixtures")]
        public static void CreateFixtures()
        {
            EnsureFolder("Assets/Testing/AssetFixtures");
            EnsureFolder(Root);
            EnsureFolder(ResourcesFolder);

            CharacterDefinition c1 = CreateOrLoadDefinition("C1");
            CharacterDefinition c2 = CreateOrLoadDefinition("C2");
            CharacterDefinition c3 = CreateOrLoadDefinition("C3");
            CharacterDefinition c4 = CreateOrLoadDefinition("C4");
            CharacterDefinition c5 = CreateOrLoadDefinition("C5");

            string sharedPath = Root + "/SharedCharacterTest.prefab";
            string otherPath = Root + "/OtherCharacterTest.prefab";
            EnsurePrefab(sharedPath, PrimitiveType.Cube, true);
            EnsurePrefab(otherPath, PrimitiveType.Sphere, true);
            string brokenPath = Root + "/NoPresenterTest.prefab";
            EnsurePrefab(brokenPath, PrimitiveType.Capsule, false);

            string sharedGuid = RegisterAddressable(sharedPath, "ArcheusTests/SharedCharacter");
            string otherGuid = RegisterAddressable(otherPath, "ArcheusTests/OtherCharacter");
            string brokenGuid = RegisterAddressable(brokenPath, "ArcheusTests/NoPresenter");

            var lookup = AssetDatabase.LoadAssetAtPath<CharacterVisualLookup>(LookupPath);
            if (lookup == null)
            {
                lookup = ScriptableObject.CreateInstance<CharacterVisualLookup>();
                AssetDatabase.CreateAsset(lookup, LookupPath);
            }

            PopulateEntries(
                lookup,
                (c1, new AssetReferenceGameObject(sharedGuid)),
                (c2, new AssetReferenceGameObject(sharedGuid)),
                (c3, new AssetReferenceGameObject(otherGuid)),
                // Deliberately absent addressable for failure-path tests.
                (c4, new AssetReferenceGameObject("00000000000000000000000000000001")),
                (c5, new AssetReferenceGameObject(brokenGuid))
            );

            EditorUtility.SetDirty(lookup);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("Archeus battle asset test fixtures are ready: " + LookupPath);
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;

            int lastSlash = path.LastIndexOf('/');
            string parent = path.Substring(0, lastSlash);
            string name = path.Substring(lastSlash + 1);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }

        private static CharacterDefinition CreateOrLoadDefinition(string id)
        {
            string path = Root + "/" + id + "_AssetTest.asset";
            var definition = AssetDatabase.LoadAssetAtPath<CharacterDefinition>(path);
            if (definition == null)
            {
                definition = ScriptableObject.CreateInstance<CharacterDefinition>();
                AssetDatabase.CreateAsset(definition, path);
            }
            definition.ID = id;
            EditorUtility.SetDirty(definition);
            return definition;
        }

        private static void EnsurePrefab(string path, PrimitiveType primitive, bool needsPresenter)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
            {
                GameObject fresh = GameObject.CreatePrimitive(primitive);
                fresh.name = System.IO.Path.GetFileNameWithoutExtension(path);
                try
                {
                    PrefabUtility.SaveAsPrefabAsset(fresh, path);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(fresh);
                }
            }

            // Updating existing fixtures is deliberate: regenerating the same GUID must
            // make earlier catalogue/session fixtures usable by presenter integration tests.
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                CharacterPresenter presenter = root.GetComponent<CharacterPresenter>();
                if (needsPresenter && presenter == null)
                    root.AddComponent<CharacterPresenter>();
                if (!needsPresenter && presenter != null)
                    UnityEngine.Object.DestroyImmediate(presenter);
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static string RegisterAddressable(string path, string address)
        {
            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(
                true
            );
            if (settings == null || settings.DefaultGroup == null)
                throw new InvalidOperationException(
                    "Addressables settings/default group unavailable."
                );

            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
                throw new InvalidOperationException("No GUID for prefab: " + path);

            AddressableAssetEntry entry = settings.CreateOrMoveEntry(guid, settings.DefaultGroup);
            entry.address = address;
            EditorUtility.SetDirty(settings);
            return guid;
        }

        private static void PopulateEntries(
            CharacterVisualLookup lookup,
            params (CharacterDefinition Definition, AssetReferenceGameObject Prefab)[] contents
        )
        {
            Type entryType = typeof(CharacterVisualLookup).GetNestedType(
                "Entry",
                BindingFlags.NonPublic
            );
            if (entryType == null)
                throw new MissingMemberException("CharacterVisualLookup.Entry");

            FieldInfo definitionField = entryType.GetField(
                "definition",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            FieldInfo prefabField = entryType.GetField(
                "prefab",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            FieldInfo entriesField = typeof(CharacterVisualLookup).GetField(
                "entries",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            if (definitionField == null || prefabField == null || entriesField == null)
                throw new MissingMemberException("CharacterVisualLookup serialized entry fields");

            IList entries = (IList)
                Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));
            foreach (var item in contents)
            {
                object entry = Activator.CreateInstance(entryType, true);
                definitionField.SetValue(entry, item.Definition);
                prefabField.SetValue(entry, item.Prefab);
                entries.Add(entry);
            }
            entriesField.SetValue(lookup, entries);

            // The catalogue keeps a nonserialized cached dictionary. Ensure it
            // is invalidated if this menu is run twice in the same Editor session.
            FieldInfo cacheField = typeof(CharacterVisualLookup).GetField(
                "prefabLookup",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            cacheField?.SetValue(lookup, null);
        }
    }
}
#endif
