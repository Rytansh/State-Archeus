using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.State;
using Archeus.Core.Debugging;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Presentation.Input
{
    public sealed class GeneralStageInputController : MonoBehaviour
    {
        [SerializeField]
        private GeneralStageControlsView generalControls;

        [SerializeField]
        private BattleLaunchCoordinator launchCoordinator;

        [SerializeField]
        private BattleSelectionController selectionController;

        private void OnEnable()
        {
            if (generalControls == null || launchCoordinator == null)
            {
                Debug.LogError("[General input error] Missing references.", this);

                enabled = false;
                return;
            }

            generalControls.RevertStageRequested += OnRevertRequested;
            generalControls.CommitStageRequested += OnCommitRequested;
        }

        private void OnDisable()
        {
            if (generalControls != null)
            {
                generalControls.RevertStageRequested -= OnRevertRequested;
                generalControls.CommitStageRequested -= OnCommitRequested;
            }
        }

        private void OnRevertRequested()
        {
            if (!EnsureUpdatedBattleState(out BattlePresentationState battle))
                return;

            if (battle.Phase != BattlePhase.Drawing && battle.Phase != BattlePhase.Planning)
                return;

            if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
                return;

            gateway.RequestRevertStage(battle.BattleRuntimeID, battle.ActiveSide);

            selectionController?.ClearSelection();
        }

        private void OnCommitRequested()
        {
            if (!EnsureUpdatedBattleState(out BattlePresentationState battle))
                return;

            if (battle.Phase != BattlePhase.Drawing && battle.Phase != BattlePhase.Planning)
                return;

            if (!TryGetGateway(battle.BattleRuntimeID, out BattleInputGateway gateway))
                return;

            switch (battle.Phase)
            {
                case BattlePhase.Drawing:
                    gateway.RequestEndDrawing(battle.BattleRuntimeID, battle.ActiveSide);
                    break;

                case BattlePhase.Planning:
                    gateway.RequestEndPlanning(battle.BattleRuntimeID, battle.ActiveSide);
                    break;
            }

            selectionController?.ClearSelection();
        }

        private bool EnsureUpdatedBattleState(out BattlePresentationState battle)
        {
            return BattleInteractionMirror.TryRead(launchCoordinator, out battle, out _);
        }

        private static bool TryGetGateway(ulong battleID, out BattleInputGateway gateway)
        {
            gateway = null;

            WorldContext context = RunBootstrap.RootContext;

            if (context == null || !context.TryResolve(out gateway))
            {
                Debug.LogError("[General Interaction] BattleInputGateway unavailable.");

                return false;
            }

            return gateway.IsBattleInputAllowed(battleID);
        }
    }
}
