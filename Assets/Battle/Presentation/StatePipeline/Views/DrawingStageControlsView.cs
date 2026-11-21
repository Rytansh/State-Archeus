using System;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Presentation.State;
using Archeus.Game.BattleLoading;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UI;

namespace Archeus.Battle.Presentation.Input
{
    public sealed class DrawingStageControlsView : MonoBehaviour
    {
        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [SerializeField]
        private GameObject controlsRoot;

        [SerializeField]
        private Button replenishButton;

        public event Action ReplenishRequested;

        private void Awake()
        {
            SetVisible(false);
        }

        private void OnEnable()
        {
            if (replenishButton != null)
                replenishButton.onClick.AddListener(OnReplenishClicked);
        }

        private void OnDisable()
        {
            if (replenishButton != null)
                replenishButton.onClick.RemoveListener(OnReplenishClicked);
        }

        private void Update()
        {
            bool visible =
                BattleInteractionMirror.TryRead(
                    launchCoordinator,
                    out BattlePresentationState battle,
                    out EntityManager _
                )
                && battle.Phase == BattlePhase.Drawing;

            SetVisible(visible);
        }

        private void SetVisible(bool visible)
        {
            if (controlsRoot != null && controlsRoot.activeSelf != visible)
            {
                controlsRoot.SetActive(visible);
            }
        }

        private void OnReplenishClicked()
        {
            ReplenishRequested?.Invoke();
        }
    }
}
