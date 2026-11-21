using System;
using System.Collections;
using System.Collections.Generic;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Components.Requests;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Assets;
using Archeus.Battle.Systems.Presentation;
using Archeus.Game.Bootstrap;
using Archeus.Game.Input;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Game.BattleLoading
{
    public enum BattleLaunchStage : byte
    {
        Idle,
        LoadingAssets,
        WaitingForSimulation,
        WaitingForPresentation,
        Active,
        Failed,
    }

    /// <summary>Scene-side owner of one battle launch. The simulation remains asset-agnostic.</summary>
    public sealed class BattleLaunchCoordinator : MonoBehaviour
    {
        [Header("Required")]
        [SerializeField]
        private CharacterVisualLookup characterVisuals;

        [SerializeField]
        private CanvasGroup loadingCover;

        [Header("Visual instances")]
        [SerializeField]
        private Transform characterInstanceRoot;

        [Header("Startup")]
        [SerializeField, Min(0f)]
        private float startupTimeoutSeconds = 90f;

        private World simulationWorld;
        private World presentationWorld;
        private BattlePresentationBridge bridge;
        private BattleInputGateway inputGateway;
        private WorldContext applicationContext;
        private Entity stagedRequest = Entity.Null;
        private StartBattleRequest startRequest;
        private BattleAssetLoadSession assets;
        private CharacterPresenterFactory factory;
        private BattleFieldViewBindingSystem fieldBinding;
        private bool ownsLaunch;
        private bool cleanedUp;
        private bool applicationQuitting;
        private float stageEnteredAt;

        public BattleLaunchStage Stage { get; private set; } = BattleLaunchStage.Idle;
        public string Error { get; private set; }
        public bool CanAcceptGameplayInput => Stage == BattleLaunchStage.Active;

        private void Awake() => SetLoadingCover(true);

        /// <summary>
        /// Production entry point: obtains the already-bootstrapped application input gateway.
        /// </summary>
        public bool Begin(World world, Entity loadoutEntity, StartBattleRequest request)
        {
            WorldContext context = RunBootstrap.RootContext;
            BattleInputGateway gateway = null;
            context?.TryResolve(out gateway);
            return Begin(world, loadoutEntity, request, gateway, context);
        }

        /// <summary>
        /// The overload permits an explicit gateway for isolated integration tests or hosts.
        /// Caller supplies a loadout with BattlePlayerEntry/PlayerDeckEntry buffers and NO
        /// StartBattleRequest; this coordinator adds it only after Addressables are ready.
        /// </summary>
        public bool Begin(
            World world,
            Entity loadoutEntity,
            StartBattleRequest request,
            BattleInputGateway gateway,
            WorldContext context = null
        )
        {
            if (Stage != BattleLaunchStage.Idle)
                return false;
            if (characterVisuals == null || loadingCover == null)
                return Fail("Assign CharacterVisualLookup and Loading Cover in the Inspector.");
            if (gateway == null)
                return Fail(
                    "BattleInputGateway unavailable; refusing an ungated graphical launch."
                );
            if (world == null || !world.IsCreated || !world.EntityManager.Exists(loadoutEntity))
                return Fail("The staged battle loadout is missing.");

            EntityManager em = world.EntityManager;
            if (
                !em.HasBuffer<BattlePlayerEntry>(loadoutEntity)
                || !em.HasBuffer<PlayerDeckEntry>(loadoutEntity)
                || em.HasComponent<StartBattleRequest>(loadoutEntity)
            )
                return Fail("Loadout needs player/deck buffers without StartBattleRequest.");

            simulationWorld = world;
            stagedRequest = loadoutEntity;
            startRequest = request;
            inputGateway = gateway;
            applicationContext = context;
            ownsLaunch = true;
            cleanedUp = false;
            Error = null;
            SetLoadingCover(true);
            inputGateway.BlockBattle(request.BattleID); // Also purges pre-launch commands.

            var ids = new HashSet<uint>();
            foreach (BattlePlayerEntry player in em.GetBuffer<BattlePlayerEntry>(loadoutEntity))
                ids.Add(player.LeadCharacterDefinitionID);
            foreach (PlayerDeckEntry card in em.GetBuffer<PlayerDeckEntry>(loadoutEntity))
                if (card.CardType == RuntimeCardType.Character)
                    ids.Add(card.CardDefinitionID);

            assets = new BattleAssetLoadSession(characterVisuals);
            assets.BeginLoad(ids);
            if (assets.State == BattleAssetLoadState.Failed)
                return Fail("Asset preload failed: " + assets.Error);

            MoveTo(BattleLaunchStage.LoadingAssets);
            Debug.Log(
                $"[BattleLaunch] Loading {ids.Count} character definitions for battle {request.BattleID}."
            );
            return true;
        }

        private void Update()
        {
            if (Stage == BattleLaunchStage.Idle || Stage == BattleLaunchStage.Failed)
                return;
            if (
                Stage != BattleLaunchStage.Active
                && startupTimeoutSeconds > 0f
                && Time.realtimeSinceStartup - stageEnteredAt > startupTimeoutSeconds
            )
            {
                Fail($"Startup timeout while {Stage}.");
                return;
            }

            switch (Stage)
            {
                case BattleLaunchStage.LoadingAssets:
                    assets.Poll();
                    if (assets.State == BattleAssetLoadState.Failed)
                    {
                        Fail("Asset preload failed: " + assets.Error);
                        return;
                    }
                    if (assets.State != BattleAssetLoadState.Ready)
                        return;
                    if (!TryPreparePresentation(out string error))
                    {
                        if (error != null)
                            Fail(error);
                        return;
                    }
                    if (!SubmitRequest())
                        return;
                    MoveTo(BattleLaunchStage.WaitingForSimulation);
                    break;

                case BattleLaunchStage.WaitingForSimulation:
                    if (TryReadSimulationFailure(out string simulationError))
                    {
                        Fail(simulationError);
                        return;
                    }
                    if (IsSimulationReady())
                        MoveTo(BattleLaunchStage.WaitingForPresentation);
                    break;

                case BattleLaunchStage.WaitingForPresentation:
                    if (TryReadSimulationFailure(out string presentationError))
                    {
                        Fail(presentationError);
                        return;
                    }
                    if (fieldBinding == null)
                    {
                        Fail("BattleFieldViewBindingSystem is missing.");
                        return;
                    }
                    if (fieldBinding.Error != null)
                    {
                        Fail("Field presentation failed: " + fieldBinding.Error);
                        return;
                    }
                    if (!fieldBinding.IsInitialFieldReady(startRequest.BattleID))
                        return;
                    // Order matters: flip to Active, then open the only input gate.
                    MoveTo(BattleLaunchStage.Active);
                    SetLoadingCover(false);
                    inputGateway.AllowBattle(startRequest.BattleID);
                    Debug.Log(
                        $"[BattleLaunch] Battle {startRequest.BattleID}: visuals ready; input enabled."
                    );
                    break;

                case BattleLaunchStage.Active:
                    if (fieldBinding != null && fieldBinding.Error != null)
                        Fail("Field presentation failed: " + fieldBinding.Error);
                    break;
            }
        }

        private bool TryPreparePresentation(out string error)
        {
            error = null;
            if (factory != null)
                return true;
            WorldContext context = applicationContext ?? RunBootstrap.RootContext;
            if (context == null)
                return false;
            if (!context.TryResolve<BattlePresentationWorld>(out var presentation))
                return false;
            if (!context.TryResolve<BattlePresentationBridge>(out bridge))
                return false;
            presentationWorld = presentation.EcsWorld;
            if (presentationWorld == null || !presentationWorld.IsCreated)
                return false;

            fieldBinding =
                presentationWorld.GetExistingSystemManaged<BattleFieldViewBindingSystem>();
            if (fieldBinding == null)
            {
                error = "Register BattleFieldViewBindingSystem in BattlePresentationWorldProcess.";
                return false;
            }

            EntityManager em = presentationWorld.EntityManager;
            using var query = em.CreateEntityQuery(
                ComponentType.ReadOnly<PresentationRegistryReference>()
            );
            if (query.CalculateEntityCount() != 1)
            {
                error = "Presentation World needs exactly one PresentationRegistryReference.";
                return false;
            }
            var registry = em.GetComponentObject<PresentationRegistryReference>(
                query.GetSingletonEntity()
            ).Registry;
            if (registry == null)
            {
                error = "PresentationRegistry is null.";
                return false;
            }
            factory = new CharacterPresenterFactory(
                assets,
                registry,
                characterInstanceRoot != null ? characterInstanceRoot : transform
            );
            fieldBinding.Configure(factory, startRequest.BattleID);
            return true;
        }

        private bool SubmitRequest()
        {
            if (simulationWorld == null || !simulationWorld.IsCreated)
                return Fail("Simulation World was destroyed during startup.");
            EntityManager em = simulationWorld.EntityManager;
            if (!em.Exists(stagedRequest))
                return Fail("Staged loadout disappeared during loading.");
            try
            {
                em.AddComponentData(stagedRequest, startRequest);
                Debug.Log(
                    $"[BattleLaunch] Submitted StartBattleRequest for battle {startRequest.BattleID}."
                );
                return true;
            }
            catch (Exception ex)
            {
                return Fail("Start request failed: " + ex.Message);
            }
        }

        private bool IsSimulationReady()
        {
            if (simulationWorld == null || !simulationWorld.IsCreated)
                return false;
            EntityManager em = simulationWorld.EntityManager;
            using var query = em.CreateEntityQuery(
                ComponentType.ReadOnly<BattleID>(),
                ComponentType.ReadOnly<BattleState>(),
                ComponentType.ReadOnly<ActiveTurnPlayer>()
            );
            using NativeArray<Entity> battles = query.ToEntityArray(Allocator.Temp);
            foreach (Entity battle in battles)
            {
                if (em.GetComponentData<BattleID>(battle).Value != startRequest.BattleID)
                    continue;
                BattlePhase phase = em.GetComponentData<BattleState>(battle).Phase;
                if (phase >= BattlePhase.TurnStart && phase < BattlePhase.Victory)
                    return true;
            }
            return false;
        }

        private bool TryReadSimulationFailure(out string error)
        {
            error = null;
            if (simulationWorld == null || !simulationWorld.IsCreated)
            {
                error = "Simulation World was destroyed during launch.";
                return true;
            }
            EntityManager em = simulationWorld.EntityManager;
            if (!em.Exists(stagedRequest))
                return false;
            if (em.HasComponent<RosterInitialisationFailed>(stagedRequest))
                error = "Simulation roster initialisation failed.";
            else if (em.HasComponent<BattleReadinessFailed>(stagedRequest))
                error =
                    "Battle readiness failed: "
                    + em.GetComponentData<BattleReadinessFailed>(stagedRequest).Reason;
            else if (em.HasComponent<BattleStartFailed>(stagedRequest))
                error =
                    "Battle start failed: "
                    + em.GetComponentData<BattleStartFailed>(stagedRequest).Reason;
            return error != null;
        }

        private void MoveTo(BattleLaunchStage stage)
        {
            Stage = stage;
            stageEnteredAt = Time.realtimeSinceStartup;
        }

        /// <summary>Safe on loading, failed and active launches. Supports launching again.</summary>
        public void EndBattle()
        {
            SetLoadingCover(true);
            if (ownsLaunch)
                CleanupBattle();
            Error = null;
            Stage = BattleLaunchStage.Idle;
        }

        private bool Fail(string reason)
        {
            Error = reason;
            SetLoadingCover(true);
            CleanupBattle();
            Stage = BattleLaunchStage.Failed;
            Debug.LogError("[BattleLaunch] " + reason);
            return false;
        }

        private void SetLoadingCover(bool show)
        {
            if (loadingCover == null)
                return;
            loadingCover.alpha = show ? 1f : 0f;
            loadingCover.interactable = show;
            loadingCover.blocksRaycasts = show;
            loadingCover.gameObject.SetActive(show);
        }

        private void CleanupBattle()
        {
            if (cleanedUp || !ownsLaunch)
                return;
            cleanedUp = true;
            if (simulationWorld != null && simulationWorld.IsCreated)
            {
                inputGateway?.BlockBattle(startRequest.BattleID);
            }
            if (presentationWorld != null && presentationWorld.IsCreated)
                fieldBinding?.ClearBinding();

            // Stop Timeline/clear presentation state before destroying its referenced presenters.
            BattleTeardownService.ClearPresentation(
                presentationWorld,
                startRequest.BattleID,
                bridge
            );
            factory?.DestroyInstances();
            factory = null;
            BattleTeardownService.ClearSimulation(
                simulationWorld,
                startRequest.BattleID,
                stagedRequest
            );

            if (assets != null)
            {
                if (Application.isPlaying && !applicationQuitting)
                    DeferredBattleAssetRelease.Schedule(assets);
                else
                    assets.Dispose();
                assets = null;
            }
            fieldBinding = null;
            bridge = null;
            applicationContext = null;
            stagedRequest = Entity.Null;
            simulationWorld = null;
            presentationWorld = null;
            ownsLaunch = false;
        }

        [ContextMenu("Log Launch Status")]
        private void LogLaunchStatus()
        {
            Debug.Log(
                $"[BattleLaunch Diagnostics]\nStage: {Stage}\nError: {Error ?? "None"}\n"
                    + $"Asset state: {assets?.State.ToString() ?? "None"}\n"
                    + $"Field binding error: {fieldBinding?.Error ?? "None"}\n"
                    + $"Initial field ready: {fieldBinding != null && fieldBinding.IsInitialFieldReady(startRequest.BattleID)}\n"
                    + $"Input allowed: {inputGateway?.IsBattleInputAllowed(startRequest.BattleID)}"
            );
        }

        private void OnApplicationQuit() => applicationQuitting = true;

        private void OnDestroy() => CleanupBattle();
    }

    internal sealed class DeferredBattleAssetRelease : MonoBehaviour
    {
        public static void Schedule(BattleAssetLoadSession session)
        {
            var root = new GameObject("Deferred Battle Asset Release");
            DontDestroyOnLoad(root);
            var runner = root.AddComponent<DeferredBattleAssetRelease>();
            runner.StartCoroutine(runner.ReleaseNextFrame(session));
        }

        private IEnumerator ReleaseNextFrame(BattleAssetLoadSession session)
        {
            yield return null; // Unity Destroy() is deferred until end of frame.
            session.Dispose();
            Destroy(gameObject);
        }
    }
}
