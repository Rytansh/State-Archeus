using System.Collections;
using System.Reflection;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Presentation.Presenters;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Archeus.Testing.Battle.Lifecycle
{
    public sealed class BattleFieldSlotPresenterPlayModeTests
    {
        private static void Set(object obj, string fieldName, object value) =>
            obj.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(obj, value);

        [UnityTest]
        public IEnumerator SlotUsesFootAnchorTogglesVisualsAndDoesNotResetUnchangedOccupant()
        {
            var root = new GameObject("Slot test");
            var slot = root.AddComponent<BattleFieldSlotPresenter>();
            var anchor = new GameObject("Ground foot anchor");
            anchor.transform.SetParent(root.transform);
            anchor.transform.position = new Vector3(5, 0, 3);
            var empty = new GameObject("Empty visuals");
            empty.transform.SetParent(root.transform);
            var occupied = new GameObject("Occupied visuals");
            occupied.transform.SetParent(root.transform);
            var highlight = new GameObject("Highlight");
            highlight.transform.SetParent(root.transform);
            Set(slot, "side", BattleSide.SideA);
            Set(slot, "position", FieldPosition.Lead);
            Set(slot, "characterAnchor", anchor.transform);
            Set(slot, "emptyVisual", empty);
            Set(slot, "occupiedVisual", occupied);
            Set(slot, "selectionHighlight", highlight);
            var go = new GameObject("Character");
            var presenter = go.AddComponent<CharacterPresenter>();
            presenter.Initialise(23);
            try
            {
                slot.ClearOccupant();
                Assert.That(empty.activeSelf, Is.True);
                Assert.That(occupied.activeSelf, Is.False);
                slot.SetHighlighted(true);
                Assert.That(highlight.activeSelf, Is.True);
                slot.SetOccupant(presenter);
                Assert.That(slot.IsOccupied, Is.True);
                Assert.That(slot.OccupantRuntimeID, Is.EqualTo(23));
                Assert.That(go.transform.position, Is.EqualTo(anchor.transform.position));
                Assert.That(empty.activeSelf, Is.False);
                Assert.That(occupied.activeSelf, Is.True);
                go.transform.position = Vector3.one * 8;
                slot.SetOccupant(presenter);
                Assert.That(go.transform.position, Is.EqualTo(Vector3.one * 8),
                    "Reassigning an unchanged occupant must not interrupt a Timeline animation.");
                slot.ClearOccupant();
                Assert.That(slot.IsOccupied, Is.False);
                Assert.That(go.activeSelf, Is.False);
            }
            finally { Object.Destroy(go); Object.Destroy(root); }
            yield return null;
        }
    }
}
