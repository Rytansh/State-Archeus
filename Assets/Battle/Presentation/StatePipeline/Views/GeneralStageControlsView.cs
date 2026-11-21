using System;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Presentation.State;
using Archeus.Game.BattleLoading;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UI;

namespace Archeus.Battle.Presentation.Input
{
    public sealed class GeneralStageControlsView : MonoBehaviour
    {
        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [SerializeField]
        private GameObject controlsRoot;

        [SerializeField]
        private Button revertButton;

        [SerializeField]
        private Button commitButton;

        public event Action RevertStageRequested;
        public event Action CommitStageRequested;

        private void Awake()
        {
            SetVisible(false);
        }

        private void OnEnable()
        {
            if (revertButton != null)
                revertButton.onClick.AddListener(OnRevertClicked);

            if (commitButton != null)
                commitButton.onClick.AddListener(OnCommitClicked);
        }

        private void OnDisable()
        {
            if (revertButton != null)
                revertButton.onClick.RemoveListener(OnRevertClicked);

            if (commitButton != null)
                commitButton.onClick.RemoveListener(OnCommitClicked);
        }

        private void Update()
        {
            bool visible =
                BattleInteractionMirror.TryRead(
                    launchCoordinator,
                    out BattlePresentationState battle,
                    out _
                ) && (battle.Phase == BattlePhase.Drawing || battle.Phase == BattlePhase.Planning);

            SetVisible(visible);
        }

        private void SetVisible(bool visible)
        {
            if (controlsRoot != null && controlsRoot.activeSelf != visible)
            {
                controlsRoot.SetActive(visible);
            }
        }

        private void OnRevertClicked()
        {
            RevertStageRequested?.Invoke();
        }

        private void OnCommitClicked()
        {
            CommitStageRequested?.Invoke();
        }
    }
}
