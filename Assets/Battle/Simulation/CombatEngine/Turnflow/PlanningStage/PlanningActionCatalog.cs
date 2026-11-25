using System;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Scheduling;
using UnityEngine;

namespace Archeus.Battle.Presentation.Input
{
    /// <summary>
    /// Authoring-time actions for the first planning UI slice. This is NOT a source of
    /// runtime legality; simulation validates every action. Eventually replace/merge
    /// with a simulation-produced, presentation-safe action-offer projection.
    /// </summary>
    [CreateAssetMenu(
        fileName = "PlanningActionCatalog",
        menuName = "Archeus/Battle/Planning Action Catalog"
    )]
    public sealed class PlanningActionCatalog : ScriptableObject
    {
        [SerializeField]
        private PlanningActionOption[] options = Array.Empty<PlanningActionOption>();

        public int Count => options?.Length ?? 0;

        public PlanningActionOption Get(int index) => options[index];
    }

    [Serializable]
    public sealed class PlanningActionOption
    {
        [SerializeField]
        private string label = "Normal Attack";

        [Tooltip("0 allows any character definition; otherwise match this card's definition ID.")]
        [SerializeField, Min(0)]
        private int characterDefinitionID;

        [Tooltip(
            "Must match an ActionProgramBinding, or 0 for the existing normal/supercharged fallback."
        )]
        [SerializeField, Min(0)]
        private int actionDefinitionID;

        [SerializeField]
        private CharacterActionType actionType = CharacterActionType.NormalAttack;

        [SerializeField]
        private ActionTargetMode targetMode = ActionTargetMode.SingleEnemy;

        [Tooltip(
            "Optional semantic camera/stance profile handled by a separate presentation component."
        )]
        [SerializeField]
        private string presentationProfile = "Attack";

        public string Label => label;
        public uint DefinitionID => (uint)Mathf.Max(0, actionDefinitionID);
        public CharacterActionType ActionType => actionType;
        public ActionTargetMode TargetMode => targetMode;
        public string PresentationProfile => presentationProfile;

        public bool AppliesTo(uint characterDefinition) =>
            characterDefinitionID == 0 || (uint)characterDefinitionID == characterDefinition;
    }
}
