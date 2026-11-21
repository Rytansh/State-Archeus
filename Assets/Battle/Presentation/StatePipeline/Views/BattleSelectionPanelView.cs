using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Archeus.Battle.Presentation.Input
{
    public enum BattlePanelAction : byte
    {
        Place,
        CancelPlacement,
        Retreat,

        // Planning actions can be added later.
    }

    public readonly struct BattlePanelButton
    {
        public BattlePanelAction Action { get; }
        public string Label { get; }

        public BattlePanelButton(BattlePanelAction action, string label)
        {
            Action = action;
            Label = label;
        }
    }

    public sealed class BattleSelectionPanelView : MonoBehaviour
    {
        [Header("Panel")]
        [SerializeField]
        private GameObject panelRoot;

        [SerializeField]
        private TMP_Text headingText;

        [SerializeField]
        private TMP_Text detailsText;

        [Header("Actions")]
        [SerializeField]
        private Button primaryButton;

        [SerializeField]
        private TMP_Text primaryLabel;

        [SerializeField]
        private Button secondaryButton;

        [SerializeField]
        private TMP_Text secondaryLabel;

        [SerializeField]
        private Button closeButton;

        private BattlePanelButton? primaryAction;
        private BattlePanelButton? secondaryAction;

        public event Action<BattlePanelAction> ActionRequested;
        public event Action CloseRequested;

        private void Awake()
        {
            Hide();
        }

        private void OnEnable()
        {
            if (primaryButton != null)
                primaryButton.onClick.AddListener(OnPrimaryClicked);

            if (secondaryButton != null)
                secondaryButton.onClick.AddListener(OnSecondaryClicked);

            if (closeButton != null)
                closeButton.onClick.AddListener(OnCloseClicked);
        }

        private void OnDisable()
        {
            if (primaryButton != null)
                primaryButton.onClick.RemoveListener(OnPrimaryClicked);

            if (secondaryButton != null)
                secondaryButton.onClick.RemoveListener(OnSecondaryClicked);

            if (closeButton != null)
                closeButton.onClick.RemoveListener(OnCloseClicked);
        }

        public void Show(BattleSelection selection)
        {
            if (headingText != null)
            {
                headingText.text = selection.Kind switch
                {
                    BattleSelectionKind.HandCard => "Hand Card",
                    BattleSelectionKind.FieldCharacter => "Character",
                    _ => "Selection",
                };
            }

            if (detailsText != null)
            {
                detailsText.text =
                    $"Runtime ID: {selection.RuntimeID}\n"
                    + $"Definition ID: {selection.DefinitionID}\n"
                    + $"Side: {selection.Side}\n"
                    + $"Type: {selection.CardType}";
            }

            ConfigureActions(null);

            if (panelRoot != null)
                panelRoot.SetActive(true);
        }

        public void ConfigureActions(
            BattlePanelButton? primary,
            BattlePanelButton? secondary = null
        )
        {
            primaryAction = primary;
            secondaryAction = secondary;

            ConfigureButton(primaryButton, primaryLabel, primary);
            ConfigureButton(secondaryButton, secondaryLabel, secondary);
        }

        public void Hide()
        {
            ConfigureActions(null);

            if (panelRoot != null)
                panelRoot.SetActive(false);
        }

        private static void ConfigureButton(
            Button button,
            TMP_Text label,
            BattlePanelButton? action
        )
        {
            if (button == null)
                return;

            button.gameObject.SetActive(action.HasValue);

            if (action.HasValue && label != null)
                label.text = action.Value.Label;
        }

        private void OnPrimaryClicked()
        {
            if (primaryAction.HasValue)
                ActionRequested?.Invoke(primaryAction.Value.Action);
        }

        private void OnSecondaryClicked()
        {
            if (secondaryAction.HasValue)
                ActionRequested?.Invoke(secondaryAction.Value.Action);
        }

        private void OnCloseClicked()
        {
            CloseRequested?.Invoke();
        }
    }
}
