using System;
using Archeus.Battle.Components.Combat;
using UnityEngine;

namespace Archeus.Battle.Presentation.Presenters
{
    public sealed class HandView : MonoBehaviour
    {
        [SerializeField]
        private HandSlotView[] slots;
        private uint? placementFocusRuntimeID;
        public event Action<uint> CardClicked;

        private void Awake()
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot != null)
                    slot.CardClicked += OnCardClicked;
            }
        }

        private void OnDestroy()
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot != null)
                    slot.CardClicked -= OnCardClicked;
            }
        }

        private void OnCardClicked(uint runtimeID)
        {
            CardClicked?.Invoke(runtimeID);
        }

        public void SetSelectedCard(uint? runtimeID)
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot != null)
                    slot.SetSelectedCard(runtimeID);
            }
        }

        public void BeginRefresh()
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot != null)
                    slot.BeginRefresh();
            }
        }

        public void EndRefresh()
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot != null)
                    slot.EndRefresh();
            }

            RefreshPlacementVisibility();
        }

        public bool TryPresentCard(HandPosition position, uint runtimeID, uint definitionID)
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot == null || slot.Position != position)
                    continue;

                slot.Present(runtimeID, definitionID);
                return true;
            }

            Debug.LogWarning($"{name}: No HandSlotView found for {position}.");
            return false;
        }

        public void SetMaxSize(int maxSize)
        {
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] != null)
                    slots[i].SetAvailable(i < maxSize);
            }
        }

        public void SetVisible(bool visible)
        {
            gameObject.SetActive(visible);
        }

        public void SetPlacementFocus(uint? runtimeID)
        {
            placementFocusRuntimeID = runtimeID;
            RefreshPlacementVisibility();
        }

        private void RefreshPlacementVisibility()
        {
            foreach (HandSlotView slot in slots)
            {
                if (slot == null)
                    continue;

                bool visible =
                    !placementFocusRuntimeID.HasValue
                    || slot.ContainsCard(placementFocusRuntimeID.Value);

                slot.SetPlacementVisible(visible);
            }
        }
    }
}
