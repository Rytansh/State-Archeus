using Archeus.Battle.Components.Ownership;
using UnityEngine;

namespace Archeus.Battle.Presentation.Presenters
{
    /// <summary>
    /// A permanent, scene-authored position on the battlefield.
    /// Its occupant is a visual projection of simulation state, not gameplay state.
    /// </summary>
    public sealed class BattleFieldSlotPresenter : MonoBehaviour
    {
        [SerializeField]
        private BattleSide side;

        [SerializeField]
        private FieldPosition position;

        [SerializeField]
        private Transform characterAnchor;

        [SerializeField]
        private Collider selectionCollider;

        [Header("Optional slot visuals")]
        [SerializeField]
        private GameObject emptyVisual;

        [SerializeField]
        private GameObject occupiedVisual;

        [SerializeField]
        private GameObject selectionHighlight;

        private CharacterPresenter occupant;

        public BattleSide Side => side;
        public FieldPosition Position => position;
        public Transform CharacterAnchor => characterAnchor != null ? characterAnchor : transform;
        public Collider SelectionCollider => selectionCollider;
        public CharacterPresenter Occupant => occupant;
        public uint OccupantRuntimeID => occupant != null ? occupant.RuntimeID : 0;
        public bool IsOccupied => occupant != null;

        private void Awake()
        {
            RefreshVisuals();
            SetHighlighted(false);
        }

        /// <summary>
        /// Called when the presentation mirror assigns a different character to this slot.
        /// Does not repeatedly reposition a character during its attack animations.
        /// </summary>
        public void SetOccupant(CharacterPresenter presenter)
        {
            if (presenter == null)
            {
                ClearOccupant();
                return;
            }

            if (occupant == presenter)
                return;

            ClearOccupant();
            occupant = presenter;

            Transform anchor = CharacterAnchor;
            presenter.transform.SetPositionAndRotation(anchor.position, anchor.rotation);
            presenter.gameObject.SetActive(true);

            RefreshVisuals();
        }

        public void ClearOccupant()
        {
            if (occupant == null)
            {
                RefreshVisuals();
                return;
            }

            CharacterPresenter previous = occupant;
            occupant = null;

            if (previous != null && previous.gameObject.activeSelf)
                previous.gameObject.SetActive(false);

            RefreshVisuals();
        }

        public void SetHighlighted(bool highlighted)
        {
            if (selectionHighlight != null)
                selectionHighlight.SetActive(highlighted);
        }

        private void RefreshVisuals()
        {
            bool occupied = IsOccupied;

            if (emptyVisual != null)
                emptyVisual.SetActive(!occupied);

            if (occupiedVisual != null)
                occupiedVisual.SetActive(occupied);
        }
    }
}
