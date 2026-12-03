using System;
using System.Collections.Generic;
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
        PlanCharacterAction,
        ConfirmTargeting,
        CancelTargeting,
    }

    /// <summary>A presentational button; Payload is interpreted only by the controlling interaction.</summary>
    public readonly struct BattlePanelButton
    {
        public BattlePanelAction Action { get; }
        public string Label { get; }
        public int Payload { get; }
        public bool Enabled { get; }

        public BattlePanelButton(
            BattlePanelAction action,
            string label,
            int payload = -1,
            bool enabled = true
        )
        {
            Action = action;
            Label = label;
            Payload = payload;
            Enabled = enabled;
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

        [Header("Legacy actions (drawing stage compatibility)")]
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

        [Header("Data-driven actions")]
        [Tooltip("Parent RectTransform with a Vertical/Horizontal/Grid Layout Group.")]
        [SerializeField]
        private RectTransform actionListRoot;

        [Tooltip(
            "Dedicated button prefab with a TMP_Text in its children. Keep it outside the list root."
        )]
        [SerializeField]
        private Button actionButtonPrefab;

        private readonly List<Button> generatedButtons = new();
        private readonly List<BattlePanelButton> generatedActions = new();
        private BattlePanelButton? primaryAction;
        private BattlePanelButton? secondaryAction;

        // Existing drawing stage controllers still use this event.
        public event Action<BattlePanelAction> ActionRequested;

        // Planning stage receives payloads without hardcoding individual button slots.
        public event Action<BattlePanelButton> DetailedActionRequested;
        public event Action CloseRequested;

        private void Awake() => Hide();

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
            SetDetails(
                selection.Kind switch
                {
                    BattleSelectionKind.HandCard => "Hand Card",
                    BattleSelectionKind.FieldCharacter => "Character",
                    _ => "Selection",
                },
                $"Runtime ID: {selection.RuntimeID}\n"
                    + $"Definition ID: {selection.DefinitionID}\n"
                    + $"Side: {selection.Side}\nType: {selection.CardType}"
            );

            ClearActions();
            if (panelRoot != null)
                panelRoot.SetActive(true);
        }

        public void SetDetails(string heading, string details)
        {
            if (headingText != null)
                headingText.text = heading;
            if (detailsText != null)
                detailsText.text = details;
        }

        // Keep the old drawing-stage API intact.
        public void ConfigureActions(
            BattlePanelButton? primary,
            BattlePanelButton? secondary = null
        )
        {
            HideGenerated();
            primaryAction = primary;
            secondaryAction = secondary;
            ConfigureLegacyButton(primaryButton, primaryLabel, primary);
            ConfigureLegacyButton(secondaryButton, secondaryLabel, secondary);
        }

        /// <summary>Uses a pool of prefab buttons; supports any number of actions.</summary>
        public void SetActions(IReadOnlyList<BattlePanelButton> actions)
        {
            primaryAction = null;
            secondaryAction = null;
            ConfigureLegacyButton(primaryButton, primaryLabel, null);
            ConfigureLegacyButton(secondaryButton, secondaryLabel, null);

            generatedActions.Clear();
            if (actions != null)
                for (int i = 0; i < actions.Count; i++)
                    generatedActions.Add(actions[i]);

            if (actionListRoot == null || actionButtonPrefab == null)
            {
                if (generatedActions.Count != 0)
                    Debug.LogError(
                        "[Battle Selection Panel] Assign actionListRoot and actionButtonPrefab.",
                        this
                    );
                HideGenerated();
                return;
            }

            EnsurePool(generatedActions.Count);
            for (int i = 0; i < generatedButtons.Count; i++)
            {
                Button view = generatedButtons[i];
                bool visible = i < generatedActions.Count;
                view.gameObject.SetActive(visible);
                if (!visible)
                    continue;

                BattlePanelButton action = generatedActions[i];
                view.interactable = action.Enabled;
                TMP_Text text = view.GetComponentInChildren<TMP_Text>(true);
                if (text != null)
                    text.text = action.Label;
            }
        }

        private void EnsurePool(int count)
        {
            while (generatedButtons.Count < count)
            {
                int index = generatedButtons.Count;
                Button button = Instantiate(actionButtonPrefab, actionListRoot);
                button.gameObject.SetActive(false);
                button.onClick.AddListener(() => OnGeneratedClicked(index));
                generatedButtons.Add(button);
            }
        }

        private void OnGeneratedClicked(int index)
        {
            Debug.Log($"[Panel] Generated button clicked: {index}");
            if (index >= 0 && index < generatedActions.Count)
                Dispatch(generatedActions[index]);
        }

        private static void ConfigureLegacyButton(
            Button button,
            TMP_Text label,
            BattlePanelButton? action
        )
        {
            if (button == null)
                return;
            button.gameObject.SetActive(action.HasValue);
            if (!action.HasValue)
                return;
            button.interactable = action.Value.Enabled;
            if (label != null)
                label.text = action.Value.Label;
        }

        private void HideGenerated()
        {
            generatedActions.Clear();
            foreach (Button button in generatedButtons)
                if (button != null)
                    button.gameObject.SetActive(false);
        }

        private void ClearActions()
        {
            primaryAction = null;
            secondaryAction = null;
            ConfigureLegacyButton(primaryButton, primaryLabel, null);
            ConfigureLegacyButton(secondaryButton, secondaryLabel, null);
            HideGenerated();
        }

        public void Hide()
        {
            ClearActions();
            if (panelRoot != null)
                panelRoot.SetActive(false);
        }

        private void Dispatch(BattlePanelButton action)
        {
            Debug.Log(
                $"[Panel] Dispatching {action.Action}, "
                    + $"Payload: {action.Payload}, Enabled: {action.Enabled}"
            );
            if (!action.Enabled)
                return;
            ActionRequested?.Invoke(action.Action);
            DetailedActionRequested?.Invoke(action);
        }

        private void OnPrimaryClicked()
        {
            if (primaryAction.HasValue)
                Dispatch(primaryAction.Value);
        }

        private void OnSecondaryClicked()
        {
            if (secondaryAction.HasValue)
                Dispatch(secondaryAction.Value);
        }

        private void OnCloseClicked() => CloseRequested?.Invoke();
    }
}
