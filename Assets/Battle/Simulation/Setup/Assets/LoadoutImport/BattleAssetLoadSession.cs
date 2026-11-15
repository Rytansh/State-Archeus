using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Archeus.Battle.Presentation.Assets
{
    public enum BattleAssetLoadState : byte
    {
        NotStarted,
        Loading,
        Ready,
        Failed,
        Released,
    }

    public sealed class BattleAssetLoadSession : IDisposable
    {
        private readonly CharacterVisualLookup lookup;

        private readonly Dictionary<uint, string> assetByDefinition = new();

        private readonly Dictionary<string, AsyncOperationHandle<GameObject>> operations = new();

        public BattleAssetLoadState State { get; private set; } = BattleAssetLoadState.NotStarted;

        public string Error { get; private set; }

        public BattleAssetLoadSession(CharacterVisualLookup lookup)
        {
            this.lookup = lookup != null ? lookup : throw new ArgumentNullException(nameof(lookup));
        }

        public void BeginLoad(IEnumerable<uint> characterDefinitionIDs)
        {
            if (State != BattleAssetLoadState.NotStarted)
                throw new InvalidOperationException("Battle asset session has already started.");

            try
            {
                if (characterDefinitionIDs == null)
                    throw new ArgumentNullException(nameof(characterDefinitionIDs));

                var uniqueAssets = new Dictionary<string, AssetReferenceGameObject>();

                foreach (uint definitionID in characterDefinitionIDs)
                {
                    if (assetByDefinition.ContainsKey(definitionID))
                        continue;

                    if (!lookup.TryGetPrefab(definitionID, out var reference))
                        throw new InvalidOperationException(
                            $"Missing character visual: {definitionID}"
                        );

                    string assetKey = reference.AssetGUID;

                    if (string.IsNullOrEmpty(assetKey))
                        throw new InvalidOperationException(
                            $"Invalid asset GUID for character {definitionID}"
                        );

                    assetByDefinition.Add(definitionID, assetKey);
                    uniqueAssets.TryAdd(assetKey, reference);
                }

                if (uniqueAssets.Count == 0)
                    throw new InvalidOperationException("No character assets were requested.");

                State = BattleAssetLoadState.Loading;

                // Start all unique loads without waiting for each one.
                foreach (var pair in uniqueAssets)
                {
                    var handle = Addressables.LoadAssetAsync<GameObject>(pair.Value.RuntimeKey);

                    operations.Add(pair.Key, handle);
                }

                Poll();
            }
            catch (Exception exception)
            {
                Fail(exception.Message);
            }
        }

        public void Poll()
        {
            if (State != BattleAssetLoadState.Loading)
                return;

            bool pending = false;

            foreach (var pair in operations)
            {
                var handle = pair.Value;

                if (!handle.IsValid())
                {
                    Fail($"Invalid loading handle: {pair.Key}");
                    return;
                }

                if (!handle.IsDone)
                {
                    pending = true;
                    continue;
                }

                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null)
                {
                    Fail($"Failed to load character asset: {pair.Key}");
                    return;
                }
            }

            if (!pending)
                State = BattleAssetLoadState.Ready;
        }

        public bool TryGetLoadedPrefab(uint definitionID, out GameObject prefab)
        {
            prefab = null;

            if (State != BattleAssetLoadState.Ready)
                return false;

            if (!assetByDefinition.TryGetValue(definitionID, out string assetKey))
                return false;

            if (!operations.TryGetValue(assetKey, out var handle))
                return false;

            if (!handle.IsValid())
                return false;

            prefab = handle.Result;
            return prefab != null;
        }

        private void Fail(string error)
        {
            Error = error;
            ReleaseHandles();
            State = BattleAssetLoadState.Failed;
        }

        private void ReleaseHandles()
        {
            foreach (var handle in operations.Values)
            {
                if (handle.IsValid())
                    Addressables.Release(handle);
            }

            operations.Clear();
        }

        public void Dispose()
        {
            if (State == BattleAssetLoadState.Released)
                return;

            ReleaseHandles();
            assetByDefinition.Clear();

            State = BattleAssetLoadState.Released;
        }
    }
}
