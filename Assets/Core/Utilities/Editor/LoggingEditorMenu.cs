#if UNITY_EDITOR

using System;
using UnityEditor;
using UnityEngine;
using Archeus.Core.Debugging;

namespace Archeus.Core.Editor
{
    [InitializeOnLoad]
    public static class LoggingEditorMenu
    {
        private const string MenuRoot = "Archeus/Logging/";

        private static string PreferencePrefix => $"Archeus.Logging.{Application.dataPath}.";

        static LoggingEditorMenu()
        {
            LoadPreferences();

            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (
                state == PlayModeStateChange.EnteredPlayMode
                || state == PlayModeStateChange.EnteredEditMode
            )
            {
                LoadPreferences();
            }
        }

        private static void LoadPreferences()
        {
            foreach (LogCategory category in Enum.GetValues(typeof(LogCategory)))
            {
                bool enabled = EditorPrefs.GetBool(PreferencePrefix + category, true);

                ApplyCategory(category, enabled);
            }
        }

        private static void ApplyCategory(LogCategory category, bool enabled)
        {
            if (enabled)
                Logging.EnableCategory(category);
            else
                Logging.DisableCategory(category);
        }

        private static void SetCategory(LogCategory category, bool enabled)
        {
            ApplyCategory(category, enabled);

            EditorPrefs.SetBool(PreferencePrefix + category, enabled);

            Menu.SetChecked(MenuRoot + category, enabled);
        }

        private static void ToggleCategory(LogCategory category)
        {
            SetCategory(category, !Logging.IsCategoryEnabled(category));
        }

        private static bool ValidateCategory(LogCategory category)
        {
            Menu.SetChecked(MenuRoot + category, Logging.IsCategoryEnabled(category));

            return true;
        }

        [MenuItem(MenuRoot + "Enable All", false, 0)]
        private static void EnableAll()
        {
            foreach (LogCategory category in Enum.GetValues(typeof(LogCategory)))
            {
                SetCategory(category, true);
            }
        }

        [MenuItem(MenuRoot + "Disable All", false, 1)]
        private static void DisableAll()
        {
            foreach (LogCategory category in Enum.GetValues(typeof(LogCategory)))
            {
                SetCategory(category, false);
            }
        }

        [MenuItem(MenuRoot + "Testing", false, 100)]
        private static void ToggleTesting() => ToggleCategory(LogCategory.Testing);

        [MenuItem(MenuRoot + "Testing", true)]
        private static bool ValidateTesting() => ValidateCategory(LogCategory.Testing);

        [MenuItem(MenuRoot + "System", false, 101)]
        private static void ToggleSystem() => ToggleCategory(LogCategory.System);

        [MenuItem(MenuRoot + "System", true)]
        private static bool ValidateSystem() => ValidateCategory(LogCategory.System);

        [MenuItem(MenuRoot + "Simulation", false, 102)]
        private static void ToggleSimulation() => ToggleCategory(LogCategory.Simulation);

        [MenuItem(MenuRoot + "Simulation", true)]
        private static bool ValidateSimulation() => ValidateCategory(LogCategory.Simulation);

        [MenuItem(MenuRoot + "Presentation", false, 103)]
        private static void TogglePresentation() => ToggleCategory(LogCategory.Presentation);

        [MenuItem(MenuRoot + "Presentation", true)]
        private static bool ValidatePresentation() => ValidateCategory(LogCategory.Presentation);

        [MenuItem(MenuRoot + "Event", false, 104)]
        private static void ToggleEvent() => ToggleCategory(LogCategory.Event);

        [MenuItem(MenuRoot + "Event", true)]
        private static bool ValidateEvent() => ValidateCategory(LogCategory.Event);

        [MenuItem(MenuRoot + "Combat", false, 105)]
        private static void ToggleCombat() => ToggleCategory(LogCategory.Combat);

        [MenuItem(MenuRoot + "Combat", true)]
        private static bool ValidateCombat() => ValidateCategory(LogCategory.Combat);

        [MenuItem(MenuRoot + "Setup", false, 106)]
        private static void ToggleSetup() => ToggleCategory(LogCategory.Setup);

        [MenuItem(MenuRoot + "Setup", true)]
        private static bool ValidateSetup() => ValidateCategory(LogCategory.Setup);

        [MenuItem(MenuRoot + "VM", false, 107)]
        private static void ToggleVM() => ToggleCategory(LogCategory.VM);

        [MenuItem(MenuRoot + "VM", true)]
        private static bool ValidateVM() => ValidateCategory(LogCategory.VM);

        [MenuItem(MenuRoot + "RNG", false, 108)]
        private static void ToggleRNG() => ToggleCategory(LogCategory.RNG);

        [MenuItem(MenuRoot + "RNG", true)]
        private static bool ValidateRNG() => ValidateCategory(LogCategory.RNG);

        [MenuItem(MenuRoot + "Content", false, 109)]
        private static void ToggleContent() => ToggleCategory(LogCategory.Content);

        [MenuItem(MenuRoot + "Content", true)]
        private static bool ValidateContent() => ValidateCategory(LogCategory.Content);
    }
}

#endif
