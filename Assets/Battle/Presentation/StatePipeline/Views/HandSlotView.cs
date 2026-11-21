using System;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Presentation.Views;
using UnityEngine;

namespace Archeus.Battle.Presentation.Presenters
{
    public sealed class HandSlotView : MonoBehaviour
    {
        [SerializeField]
        private HandPosition position;

        [SerializeField]
        private HandCardView cardView;

        [SerializeField]
        private CanvasGroup visibilityGroup;

        private bool occupiedThisRefresh;

        public HandPosition Position => position;

        public event Action<uint> CardClicked;

        private void Awake()
        {
            if (cardView != null)
                cardView.Clicked += OnCardClicked;
        }

        private void OnDestroy()
        {
            if (cardView != null)
                cardView.Clicked -= OnCardClicked;
        }

        private void OnCardClicked(uint runtimeID)
        {
            CardClicked?.Invoke(runtimeID);
        }

        public void BeginRefresh()
        {
            occupiedThisRefresh = false;
        }

        public void Present(uint runtimeID, uint definitionID)
        {
            occupiedThisRefresh = true;

            if (cardView == null)
            {
                Debug.LogError($"{name}: HandSlotView has no HandCardView assigned.");
                return;
            }

            cardView.Show(runtimeID, definitionID);
        }

        public void EndRefresh()
        {
            if (!occupiedThisRefresh && cardView != null)
                cardView.Hide();
        }

        public void SetSelectedCard(uint? selectedRuntimeID)
        {
            if (cardView == null)
                return;

            bool selected =
                selectedRuntimeID.HasValue
                && cardView.HasCard
                && cardView.RuntimeID == selectedRuntimeID.Value;

            cardView.SetSelected(selected);
        }

        public bool ContainsCard(uint runtimeID)
        {
            return cardView != null && cardView.HasCard && cardView.RuntimeID == runtimeID;
        }

        public void SetPlacementVisible(bool visible)
        {
            if (visibilityGroup == null)
                return;

            visibilityGroup.alpha = visible ? 1f : 0f;

            visibilityGroup.interactable = visible;
            visibilityGroup.blocksRaycasts = visible;
        }

        public void SetAvailable(bool available)
        {
            gameObject.SetActive(available);
        }
    }
}
