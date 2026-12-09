using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.State;
using Archeus.Game.Bootstrap;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Presentation
{
    public sealed class BattleCameraController : MonoBehaviour
    {
        [Header("Camera")]
        [SerializeField]
        private Camera battleCamera;

        [Header("Perspective Anchors")]
        [SerializeField]
        private Transform sideAAnchor;

        [SerializeField]
        private Transform sideBAnchor;

        private ulong displayedBattleID;
        private BattleSide? displayedSide;

        private void OnDisable()
        {
            displayedBattleID = 0;
            displayedSide = null;
        }

        private void LateUpdate()
        {
            WorldContext context = RunBootstrap.RootContext;

            if (
                context == null
                || !context.TryResolve<BattlePresentationWorld>(out var presentation)
                || presentation.EcsWorld == null
                || !presentation.EcsWorld.IsCreated
            )
            {
                displayedBattleID = 0;
                displayedSide = null;
                return;
            }

            EntityManager em = presentation.EcsWorld.EntityManager;

            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<BattleVisibleState>());

            if (query.CalculateEntityCount() != 1)
            {
                displayedBattleID = 0;
                displayedSide = null;
                return;
            }

            var visible = query.GetSingleton<BattleVisibleState>();

            ulong battleID = visible.State.BattleRuntimeID;
            BattleSide side = visible.State.ActiveSide;

            if (battleID == 0)
                return;

            if (displayedBattleID == battleID && displayedSide == side)
                return;

            if (ApplyPerspective(side))
            {
                displayedBattleID = battleID;
                displayedSide = side;
            }
        }

        private bool ApplyPerspective(BattleSide side)
        {
            Transform anchor = side switch
            {
                BattleSide.SideA => sideAAnchor,
                BattleSide.SideB => sideBAnchor,
                _ => null,
            };

            if (battleCamera == null || anchor == null)
                return false;

            battleCamera.transform.SetPositionAndRotation(anchor.position, anchor.rotation);

            return true;
        }
    }
}
