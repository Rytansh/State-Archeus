
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Archeus.Battle.Presentation.Presenters
{
    public sealed class HandCardView : MonoBehaviour
    {
        [SerializeField]
        private TMP_Text runtimeIDText;

        [SerializeField]
        private TMP_Text definitionIDText;

        [SerializeField]
        private Button button;

        [SerializeField]
        private GameObject selectionHighlight;

        private uint currentRuntimeID;
        private bool hasCard;

        public uint RuntimeID => currentRuntimeID;
        public bool HasCard => hasCard;
        public bool IsSelected { get; private set; }

        public event Action<uint> Clicked;

        private void Awake()
        {
            if (button != null)
                button.onClick.AddListener(HandleClicked);

            // Show() may have activated an initially inactive card,
            // in which case its identity is already assigned.
            if (!hasCard)
                Hide();
        }

        private void OnDestroy()
        {
            if (button != null)
                button.onClick.RemoveListener(HandleClicked);
        }

        public void Show(uint runtimeID, uint definitionID)
        {
            bool changed = !hasCard || currentRuntimeID != runtimeID;

            currentRuntimeID = runtimeID;
            hasCard = true;

            // Only reset selection when the actual card changes.
            if (changed)
                SetSelected(false);

            if (runtimeIDText != null)
                runtimeIDText.text = $"Runtime: {runtimeID}";

            if (definitionIDText != null)
                definitionIDText.text = $"Definition: {definitionID}";

            gameObject.SetActive(true);
        }

        public void Hide()
        {
            currentRuntimeID = 0;
            hasCard = false;

            SetSelected(false);
            gameObject.SetActive(false);
        }

        public void SetSelected(bool selected)
        {
            IsSelected = selected && hasCard;

            if (selectionHighlight != null)
                selectionHighlight.SetActive(IsSelected);
        }

        private void HandleClicked()
        {
            if (hasCard)
                Clicked?.Invoke(currentRuntimeID);
        }
    }
}
