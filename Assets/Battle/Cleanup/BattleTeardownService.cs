using System;
using System.Collections.Generic;
using Archeus.Battle.Buffers.Input;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Components.Requests;
using Archeus.Battle.Components.Tags;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Snapshots;
using Archeus.Battle.Systems.Presentation;
using Archeus.Game.Bootstrap;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Game.BattleLoading
{
    /// <summary>
    /// Application-boundary teardown for one logical battle. Never dispose shared ECS worlds
    /// or global bootstrap services. Must be called outside an ECS system update.
    /// </summary>
    public static class BattleTeardownService
    {
        public static void ClearSimulation(
            World world,
            ulong battleID,
            Entity stagedRequest = default
        )
        {
            if (world == null || !world.IsCreated)
                return;
            EntityManager em = world.EntityManager;
            em.CompleteAllTrackedJobs();

            var battles = new List<Entity>();
            using (
                var query = em.CreateEntityQuery(
                    ComponentType.ReadOnly<BattleTag>(),
                    ComponentType.ReadOnly<BattleID>()
                )
            )
            using (NativeArray<Entity> found = query.ToEntityArray(Allocator.Temp))
                foreach (Entity entity in found)
                    if (em.GetComponentData<BattleID>(entity).Value == battleID)
                        battles.Add(entity);

            using var boundaryQuery = em.CreateEntityQuery(
                ComponentType.ReadOnly<PresentationPhaseBoundary>()
            );

            using var boundaries = boundaryQuery.ToEntityArray(Allocator.Temp);

            foreach (Entity entity in boundaries)
            {
                var boundary = em.GetComponentData<PresentationPhaseBoundary>(entity);

                if (boundary.VisibleState.State.BattleRuntimeID == battleID)
                {
                    em.DestroyEntity(entity);
                }
            }

            // Purge any queued commands for this battle even if no gateway instance is available.
            using (var query = em.CreateEntityQuery(ComponentType.ReadWrite<BattleInputCommand>()))
            using (NativeArray<Entity> inboxes = query.ToEntityArray(Allocator.Temp))
                foreach (Entity inbox in inboxes)
                {
                    var commands = em.GetBuffer<BattleInputCommand>(inbox);
                    for (int i = commands.Length - 1; i >= 0; i--)
                        if (commands[i].BattleID == battleID)
                            commands.RemoveAt(i);
                }

            // Forget publication caches BEFORE the entities disappear.
            world
                .GetExistingSystemManaged<PresentationUpdateExportSystem>()
                ?.ForgetBattle(battleID);
            world.GetExistingSystemManaged<ActionOrderExportSystem>()?.ForgetBattle(battleID);

            foreach (Entity battle in battles)
            {
                // Capture dependent entities first; do not destroy as we enumerate a live query.
                var destroy = new HashSet<Entity> { battle };
                CollectOwned(em, battle, destroy);
                CollectCommands(em, battle, destroy);
                CollectSetupRequests(em, battle, destroy);

                // Capture even legacy player requests without StageCommandOwner.
                // Unlike a global cancellation sweep, this is restricted to this battle.
                CollectPlayerRequests(em, destroy, battle);

                foreach (Entity entity in destroy)
                    if (em.Exists(entity))
                        em.DestroyEntity(entity);
            }

            // The staged loadout is application-owned and isn't necessarily OwnedBattle.
            if (stagedRequest != Entity.Null && em.Exists(stagedRequest))
                em.DestroyEntity(stagedRequest);
        }

        private static void CollectOwned(EntityManager em, Entity battle, HashSet<Entity> destroy)
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<OwnedBattle>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
                if (em.GetComponentData<OwnedBattle>(entity).Battle == battle)
                    destroy.Add(entity);
        }

        private static void CollectCommands(
            EntityManager em,
            Entity battle,
            HashSet<Entity> destroy
        )
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<StageCommandOwner>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
                if (em.GetComponentData<StageCommandOwner>(entity).Battle == battle)
                    destroy.Add(entity);
        }

        private static void CollectSetupRequests(
            EntityManager em,
            Entity battle,
            HashSet<Entity> destroy
        )
        {
            CollectBattleReference<InitialRosterConstructionRequest>(
                em,
                battle,
                destroy,
                x => x.Battle
            );
            CollectBattleReference<RosterReadyRequest>(em, battle, destroy, x => x.Battle);
            CollectBattleReference<BattleStartRequest>(em, battle, destroy, x => x.Battle);
            CollectBattleReference<RosterInitialisationFailed>(em, battle, destroy, x => x.Battle);
            CollectBattleReference<BattleReadinessFailed>(em, battle, destroy, x => x.Battle);
            CollectBattleReference<BattleStartFailed>(em, battle, destroy, x => x.Battle);
        }

        private static void CollectBattleReference<T>(
            EntityManager em,
            Entity battle,
            HashSet<Entity> destroy,
            Func<T, Entity> getBattle
        )
            where T : unmanaged, IComponentData
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<T>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
                if (getBattle(em.GetComponentData<T>(entity)) == battle)
                    destroy.Add(entity);
        }

        private static void CollectPlayerRequests(
            EntityManager em,
            HashSet<Entity> destroy,
            Entity battle
        )
        {
            CollectPlayerReference<DrawCardsRequest>(em, battle, destroy, x => x.Player);
            CollectPlayerReference<PlaceCardRequest>(em, battle, destroy, x => x.Player);
            CollectPlayerReference<RetreatCardRequest>(em, battle, destroy, x => x.Player);
            CollectPlayerReference<EndDrawingRequest>(em, battle, destroy, x => x.Player);
            CollectPlayerReference<EndPlanningRequest>(em, battle, destroy, x => x.Player);
            CollectPlayerReference<RevertStageRequest>(em, battle, destroy, x => x.Player);
        }

        private static void CollectPlayerReference<T>(
            EntityManager em,
            Entity battle,
            HashSet<Entity> destroy,
            Func<T, Entity> getPlayer
        )
            where T : unmanaged, IComponentData
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<T>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
            {
                Entity player = getPlayer(em.GetComponentData<T>(entity));
                if (
                    player != Entity.Null
                    && em.Exists(player)
                    && em.HasComponent<OwnedBattle>(player)
                    && em.GetComponentData<OwnedBattle>(player).Battle == battle
                )
                    destroy.Add(entity);
            }
        }

        public static void ClearPresentation(
            World world,
            ulong battleID,
            BattlePresentationBridge bridge = null
        )
        {
            // Transport is managed and can be cleaned even if the ECS presentation world is gone.
            bridge?.ClearBattle(battleID);
            if (world == null || !world.IsCreated)
                return;

            EntityManager em = world.EntityManager;
            em.CompleteAllTrackedJobs();
            world
                .GetExistingSystemManaged<TimelinePresentationExecutorSystem>()
                ?.CancelBattle(battleID);

            // The current presentation mirror is single-battle. Do not erase another battle's mirror.
            bool ownsMirror = false;
            using (
                var query = em.CreateEntityQuery(ComponentType.ReadOnly<BattlePresentationState>())
            )
            using (NativeArray<Entity> states = query.ToEntityArray(Allocator.Temp))
                foreach (Entity entity in states)
                    if (
                        em.GetComponentData<BattlePresentationState>(entity).BattleRuntimeID
                        == battleID
                    )
                        ownsMirror = true;

            using (
                var query = em.CreateEntityQuery(
                    ComponentType.ReadOnly<BattlePresentationRunnerReference>()
                )
            )
            using (NativeArray<Entity> runners = query.ToEntityArray(Allocator.Temp))
                foreach (Entity entity in runners)
                {
                    var runner = em.GetComponentObject<BattlePresentationRunnerReference>(
                        entity
                    ).Runner;
                    if (
                        runner != null
                        && (
                            runner.ActivePlan?.BattleRuntimeID == battleID
                            || (ownsMirror && runner.ActivePlan == null)
                        )
                    )
                        runner.CancelPlayback();
                }

            // Drop only this battle's pending fact stream and action packets/plans.
            using (var query = em.CreateEntityQuery(ComponentType.ReadWrite<PresentationFact>()))
            using (NativeArray<Entity> inboxes = query.ToEntityArray(Allocator.Temp))
                foreach (Entity inbox in inboxes)
                {
                    var facts = em.GetBuffer<PresentationFact>(inbox);
                    for (int i = facts.Length - 1; i >= 0; i--)
                        if (facts[i].FactMetadata.BattleRuntimeID == battleID)
                            facts.RemoveAt(i);
                }

            using (
                var query = em.CreateEntityQuery(ComponentType.ReadOnly<PresentationActionPacket>())
            )
            using (NativeArray<Entity> packets = query.ToEntityArray(Allocator.Temp))
                foreach (Entity entity in packets)
                    if (
                        em.GetComponentData<PresentationActionPacket>(entity).BattleRuntimeID
                        == battleID
                    )
                        em.DestroyEntity(entity);

            using (
                var query = em.CreateEntityQuery(
                    ComponentType.ReadOnly<PresentationExecutionPlanReference>()
                )
            )
            using (NativeArray<Entity> plans = query.ToEntityArray(Allocator.Temp))
                foreach (Entity entity in plans)
                {
                    var plan = em.GetComponentObject<PresentationExecutionPlanReference>(
                        entity
                    ).Plan;
                    if (plan != null && plan.BattleRuntimeID == battleID)
                        em.DestroyEntity(entity);
                }

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<ActionOrderMirror>()))
            using (NativeArray<Entity> mirrors = query.ToEntityArray(Allocator.Temp))
                foreach (Entity entity in mirrors)
                {
                    var mirror = em.GetComponentObject<ActionOrderMirror>(entity);
                    if (mirror.State?.BattleID == battleID)
                    {
                        mirror.State = null;
                        mirror.Transitions.Clear();
                    }
                }

            if (!ownsMirror)
                return;

            // These ECS mirror records are not individually tagged with battle ownership.
            // They collectively belong to the SINGLE current BattlePresentationState.
            DestroyAll<BattlePresentationState>(em);
            DestroyAll<PresentationMirrorRevision>(em);
            DestroyAll<CardPresentationState>(em);
            DestroyAll<CharacterPresentationState>(em);
            DestroyAll<HandPresentationState>(em);
            DestroyAll<PlayerPresentationState>(em);
        }

        private static void DestroyAll<T>(EntityManager em)
            where T : unmanaged, IComponentData
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<T>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
                if (em.Exists(entity))
                    em.DestroyEntity(entity);
        }
    }
}
