using System;
using Archeus.Battle.Presentation.State;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Archeus.Battle.Presentation.Input
{
    // A pooled, purely presentational row. Never stores a mutable queue index as identity.
    public sealed class ActionQueueRowView : MonoBehaviour
    {
        [SerializeField]
        private TMP_Text description;

        [SerializeField]
        private Button removeButton;

        [SerializeField]
        private Button moveUpButton;

        [SerializeField]
        private Button moveDownButton;

        private uint queueActionID;
        private bool editable;
        public event Action<uint> RemoveRequested;
        public event Action<uint, int> MoveRequested;

        private void OnEnable()
        {
            if (removeButton != null)
                removeButton.onClick.AddListener(Remove);
            if (moveUpButton != null)
                moveUpButton.onClick.AddListener(MoveUp);
            if (moveDownButton != null)
                moveDownButton.onClick.AddListener(MoveDown);
        }

        private void OnDisable()
        {
            if (removeButton != null)
                removeButton.onClick.RemoveListener(Remove);
            if (moveUpButton != null)
                moveUpButton.onClick.RemoveListener(MoveUp);
            if (moveDownButton != null)
                moveDownButton.onClick.RemoveListener(MoveDown);
        }

        public void Bind(ActionOrderItem item, int index, int count, bool canEdit)
        {
            queueActionID = item.QueueActionID;
            editable = canEdit;
            if (description != null)
            {
                string target =
                    item.TargetRuntimeID != 0
                        ? $"#{item.TargetRuntimeID}"
                        : item.TargetMode.ToString();
                description.text =
                    $"{index + 1}. #{item.SourceRuntimeID}  {item.ActionType} → {target}";
            }
            SetControl(removeButton, editable, editable);
            SetControl(moveUpButton, editable, editable && index > 0);
            SetControl(moveDownButton, editable, editable && index + 1 < count);
        }

        private static void SetControl(Button button, bool visible, bool interactable)
        {
            if (button == null)
                return;
            button.gameObject.SetActive(visible);
            button.interactable = interactable;
        }

        private void Remove()
        {
            if (editable)
                RemoveRequested?.Invoke(queueActionID);
        }

        private void MoveUp()
        {
            if (editable)
                MoveRequested?.Invoke(queueActionID, -1);
        }

        private void MoveDown()
        {
            if (editable)
                MoveRequested?.Invoke(queueActionID, 1);
        }
    }
}
