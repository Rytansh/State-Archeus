using Archeus.Battle.Presentation.State;
using Archeus.Game.BattleLoading;
using Archeus.Game.Bootstrap;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.Presentation.Input
{
    public static class BattleInteractionMirror
    {
        public static bool TryRead(
            BattleLaunchCoordinator coordinator,
            out BattlePresentationState battle,
            out EntityManager em
        )
        {
            battle = default;
            em = default;

            if (coordinator == null || !coordinator.CanAcceptGameplayInput)
                return false;

            WorldContext context = RunBootstrap.RootContext;

            if (
                context == null
                || !context.TryResolve<BattlePresentationWorld>(
                    out BattlePresentationWorld presentation
                )
            )
                return false;

            World world = presentation.EcsWorld;

            if (world == null || !world.IsCreated)
                return false;

            em = world.EntityManager;

            using var battleQuery = em.CreateEntityQuery(
                ComponentType.ReadOnly<BattlePresentationState>()
            );

            using var revisionQuery = em.CreateEntityQuery(
                ComponentType.ReadOnly<PresentationMirrorRevision>()
            );

            if (
                battleQuery.CalculateEntityCount() != 1
                || revisionQuery.CalculateEntityCount() != 1
            )
                return false;

            battle = battleQuery.GetSingleton<BattlePresentationState>();

            PresentationMirrorRevision revision =
                revisionQuery.GetSingleton<PresentationMirrorRevision>();

            return revision.Status == PresentationMirrorSyncStatus.Synchronized
                && revision.BattleRuntimeID == battle.BattleRuntimeID;
        }

        public static bool TryGetCard(
            EntityManager em,
            uint runtimeID,
            out CardPresentationState result
        )
        {
            result = default;

            if (runtimeID == 0)
                return false;

            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<CardPresentationState>());

            using NativeArray<CardPresentationState> cards =
                query.ToComponentDataArray<CardPresentationState>(Allocator.Temp);

            foreach (CardPresentationState card in cards)
            {
                if (card.RuntimeID != runtimeID)
                    continue;

                result = card;
                return true;
            }

            return false;
        }
    }
}
