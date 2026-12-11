using UnityEngine;

[CreateAssetMenu(menuName = "Definition/Ability Program")]
public class AbilityProgramDefinition : ScriptableObject
{
    public string ID;

    [TextArea(20, 50)]
    public string Source;
}
