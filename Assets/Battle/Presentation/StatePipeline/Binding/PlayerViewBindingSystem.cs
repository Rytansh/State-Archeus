using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Systems.Presentation
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(BattlePresentationGroup), OrderLast = true)]
    public partial class PlayerViewBindingSystem : SystemBase
    {
        private BattleUIView battleUIView;

        protected override void OnUpdate()
        {
            EnsureBattleUIView();

            if (battleUIView == null)
                return;

            if (SystemAPI.TryGetSingleton(out BattleVisibleState visible))
            {
                battleUIView.SetDisplayedSide(visible.State.ActiveSide);
            }

            battleUIView.BeginRefresh();

            BindPlayers();
            BindHands();
            BindCards();

            battleUIView.EndRefresh();

            bool showHand = false;
            BattleSide handSide = default;

            if (
                SystemAPI.TryGetSingleton(out BattlePresentationState battle)
                && SystemAPI.TryGetSingleton(out BattleVisibleState visibleBattle)
                && SystemAPI.TryGetSingleton(out PresentationMirrorRevision revision)
            )
            {
                ActionOrderSnapshot order = ActionOrderMirrorAccess.Get(EntityManager).State;

                handSide = visibleBattle.State.ActiveSide;

                showHand =
                    revision.BattleRuntimeID == battle.BattleRuntimeID
                    && revision.Status == PresentationMirrorSyncStatus.Synchronized
                    && visibleBattle.State.BattleRuntimeID == battle.BattleRuntimeID
                    && visibleBattle.State.TurnNumber == battle.TurnNumber
                    && visibleBattle.State.ActiveSide == battle.ActiveSide
                    && visibleBattle.State.Phase == BattlePhase.Drawing
                    && battle.Phase == BattlePhase.Drawing
                    && order != null
                    && order.BattleID == battle.BattleRuntimeID
                    && order.ActiveContextID == visibleBattle.ActiveContextID
                    && order.PhaseEpoch == visibleBattle.PhaseEpoch;
            }

            SetHandVisible(BattleSide.SideA, showHand && handSide == BattleSide.SideA);

            SetHandVisible(BattleSide.SideB, showHand && handSide == BattleSide.SideB);
        }

        private void BindPlayers()
        {
            foreach (
                RefRO<PlayerPresentationState> state in SystemAPI.Query<
                    RefRO<PlayerPresentationState>
                >()
            )
            {
                if (!battleUIView.TryGetPlayer(state.ValueRO.Side, out PlayerView player))
                {
                    continue;
                }

                player.SetActionPoints(state.ValueRO.ActionPoints);
            }
        }

        private void BindHands()
        {
            foreach (
                RefRO<HandPresentationState> state in SystemAPI.Query<
                    RefRO<HandPresentationState>
                >()
            )
            {
                if (!battleUIView.TryGetPlayer(state.ValueRO.Side, out PlayerView player))
                {
                    continue;
                }

                player.SetMaxHandSize(state.ValueRO.MaxSize);
            }
        }

        private void BindCards()
        {
            foreach (
                RefRO<CardPresentationState> state in SystemAPI.Query<
                    RefRO<CardPresentationState>
                >()
            )
            {
                CardPresentationState card = state.ValueRO;

                if (!card.Location.TryGetHandPosition(out var handPosition))
                {
                    continue;
                }

                if (!battleUIView.TryGetPlayer(card.Side, out PlayerView player))
                {
                    continue;
                }

                if (player.Hand == null)
                {
                    continue;
                }

                player.Hand.TryPresentCard(handPosition, card.RuntimeID, card.DefinitionID);
            }
        }

        private void EnsureBattleUIView()
        {
            if (battleUIView != null)
            {
                return;
            }

            battleUIView = Object.FindFirstObjectByType<BattleUIView>();
        }

        private void SetHandVisible(BattleSide side, bool visible)
        {
            if (!battleUIView.TryGetPlayer(side, out PlayerView player))
                return;

            if (player.Hand == null)
                return;

            // Avoid repeatedly toggling the GameObject every frame.
            if (player.Hand.gameObject.activeSelf != visible)
                player.Hand.SetVisible(visible);
        }
    }
}
