using System;
using System.Collections.Generic;
using UnityEngine;

namespace Archeus.Battle.Presentation
{
    // MVP content discovery. Later replace Resources with a generated/addressable manifest;
    // the stable ID and runtime scheduler do not change.
    public sealed class ActionPresentationLibrary
    {
        private readonly Dictionary<uint, CharacterActionDefinition> definitions = new();

        public ActionPresentationLibrary(PresentationRecipeRegistry recipes)
        {
            foreach (var definition in Resources.LoadAll<CharacterActionDefinition>("Archeus/Actions"))
            {
                uint id = definition.DefinitionID;
                if (id == 0 || !definitions.TryAdd(id, definition))
                    throw new InvalidOperationException($"Invalid or duplicate action presentation ID: {definition.ID}.");
                if (definition.Recipe == null)
                {
                    Debug.LogWarning($"[Action Content] No presentation recipe for {definition.ID}.", definition);
                    continue;
                }
                if (!recipes.Register(id, definition.Recipe))
                    throw new InvalidOperationException($"Duplicate recipe registration for {definition.ID}.");
            }
        }

        public bool TryGet(uint definitionID, out CharacterActionDefinition definition) =>
            definitions.TryGetValue(definitionID, out definition);
    }
}
