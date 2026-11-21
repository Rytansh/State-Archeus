using System;
using Archeus.Battle.Presentation.Presenters;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Archeus.Battle.Presentation.Input
{
    public sealed class BattlefieldRaycaster : MonoBehaviour
    {
        [Header("Raycasting")]
        [SerializeField]
        private Camera raycastCamera;

        [SerializeField]
        private LayerMask slotLayerMask;

        [SerializeField]
        private LayerMask characterLayerMask;

        [SerializeField]
        private LayerMask occluderLayerMask;

        [SerializeField, Min(0.1f)]
        private float maxRayDistance = 250f;

        public event Action<BattleFieldSlotPresenter> SlotClicked;
        public event Action<CharacterPresenter> CharacterClicked;

        public event Action BackgroundClicked;

        private void Update()
        {
            Mouse mouse = Mouse.current;

            if (mouse == null || !mouse.leftButton.wasPressedThisFrame)
                return;

            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                return;

            Camera camera = raycastCamera != null ? raycastCamera : Camera.main;

            if (camera == null)
                return;

            Ray ray = camera.ScreenPointToRay(mouse.position.ReadValue());

            int mask = slotLayerMask.value | characterLayerMask.value | occluderLayerMask.value;

            if (
                !Physics.Raycast(
                    ray,
                    out RaycastHit hit,
                    maxRayDistance,
                    mask,
                    QueryTriggerInteraction.Collide
                )
            )
            {
                BackgroundClicked?.Invoke();
                return;
            }

            int hitLayer = 1 << hit.collider.gameObject.layer;

            // Clicking scenery counts as clicking the background.
            if ((occluderLayerMask.value & hitLayer) != 0)
            {
                BackgroundClicked?.Invoke();
                return;
            }

            if ((characterLayerMask.value & hitLayer) != 0)
            {
                CharacterPresenter character =
                    hit.collider.GetComponentInParent<CharacterPresenter>();

                if (character != null)
                    CharacterClicked?.Invoke(character);
                else
                    BackgroundClicked?.Invoke();

                return;
            }

            if ((slotLayerMask.value & hitLayer) != 0)
            {
                BattleFieldSlotPresenter slot =
                    hit.collider.GetComponentInParent<BattleFieldSlotPresenter>();

                if (slot != null && hit.collider == slot.SelectionCollider)
                    SlotClicked?.Invoke(slot);
                else
                    BackgroundClicked?.Invoke();

                return;
            }

            BackgroundClicked?.Invoke();
        }
    }
}
