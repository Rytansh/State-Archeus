using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(menuName = "Definition/Ability Program")]
public class AbilityProgramDefinition : ScriptableObject
{
    public string ID;
    public List<GameplayMemoryVariable> InvocationMemory = new();
    public List<GameplayMemoryVariable> ActionMemory = new();

    [TextArea(20, 50)]
    public string Source;
}
