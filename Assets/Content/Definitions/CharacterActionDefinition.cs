using Archeus.Battle.Data.Actions;
using Archeus.Battle.Presentation.Recipes;
using Archeus.Battle.Scheduling;
using UnityEngine;

[CreateAssetMenu(fileName = "CharacterAction", menuName = "Definition/Character Action")]
public sealed class CharacterActionDefinition : ScriptableObject
{
    // Stable content ID, independent of the display name or asset filename.
    public string ID;
    public CharacterActionType ActionType = CharacterActionType.NormalAttack;
    public AbilityProgramDefinition Program;
    public ActionTargetMode TargetMode = ActionTargetMode.SingleEnemy;
    [Min(0)] public int EnergyCost;

    [Header("Presentation (not used in gameplay validation)")]
    public string DisplayName;
    public string PresentationProfile = "Attack";
    public PresentationRecipe Recipe;

    public uint DefinitionID => StableHash32.HashFromString(ID);
}
